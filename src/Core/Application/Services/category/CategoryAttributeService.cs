using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class CategoryAttributeService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IMemoryCache? _memoryCache;
    private readonly IRedisCacheService? _cacheService;

    public CategoryAttributeService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IMemoryCache? memoryCache = null,
        IRedisCacheService? cacheService = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _memoryCache = memoryCache;
        _cacheService = cacheService;
    }

    public async Task<IEnumerable<CategoryAttributeDefinitionDto>> GetCategoryAttributeDefinitionsAsync(int categoryId)
    {
        var version = await ReferenceCacheHelper.GetVersionAsync(
            _memoryCache,
            _cacheService,
            ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);

        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoryAttributeDefinitionsByCategory(categoryId, version),
            async () =>
            {
                var attributes = await _unitOfWork.CategoryAttributeDefinitions.GetActiveByCategoryIdAsync(categoryId);
                return attributes.Select(ToCategoryAttributeDefinitionDto).ToList();
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<IEnumerable<CategoryAttributeDefinitionDto>> GetCategoryAttributeDefinitionsAsync(IEnumerable<int> categoryIds)
    {
        var distinctIds = categoryIds?.Distinct().OrderBy(id => id).ToList() ?? new List<int>();
        if (distinctIds.Count == 0)
        {
            return Array.Empty<CategoryAttributeDefinitionDto>();
        }

        if (distinctIds.Count == 1)
        {
            return await GetCategoryAttributeDefinitionsAsync(distinctIds[0]);
        }

        var version = await ReferenceCacheHelper.GetVersionAsync(
            _memoryCache,
            _cacheService,
            ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);

        var cacheKey = $"ref:cat-attr-defs:v{version}:cats:{string.Join(",", distinctIds)}";
        return await ReferenceCacheHelper.GetOrCreateAsync(
            cacheKey,
            async () =>
            {
                var attributes = await _unitOfWork.CategoryAttributeDefinitions.GetActiveByCategoryIdsAsync(distinctIds);
                return attributes.Select(ToCategoryAttributeDefinitionDto).ToList();
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<CategoryAttributeDefinitionDto> AssignCategoryAttributeDefinitionAsync(int categoryId, AssignCategoryAttributeDefinitionDto request)
    {
        var attributeExists = await _unitOfWork.CategoryAttributeDefinitions.ActiveAttributeDefinitionExistsAsync(request.AttributeDefinitionId);
        if (!attributeExists) throw new ArgumentException("Attribute definition does not exist.");

        var exists = await _unitOfWork.CategoryAttributeDefinitions.ActiveAssignmentExistsAsync(categoryId, request.AttributeDefinitionId);
        if (exists) throw new InvalidOperationException("Attribute is already assigned to this category.");

        var categoryAttribute = new CategoryAttributeDefinition
        {
            CategoryId = categoryId,
            AttributeDefinitionId = request.AttributeDefinitionId,
            IsRequired = request.IsRequired,
            SortOrder = request.SortOrder,
            IsVisibleOnProductPage = request.IsVisibleOnProductPage,
            IsFilterable = request.IsFilterable
        };

        await _unitOfWork.CategoryAttributeDefinitions.AddAsync(categoryAttribute);
        await _unitOfWork.SaveChangesAsync();
        await ReferenceCacheHelper.InvalidateCategoryAttributeDefinitionsAsync(_memoryCache, _cacheService);

        var created = await _unitOfWork.CategoryAttributeDefinitions.GetActiveWithAttributeDefinitionAsync(categoryAttribute.Id);
        return ToCategoryAttributeDefinitionDto(created ?? categoryAttribute);
    }

    public async Task<CategoryAttributeDefinitionDto> UpdateCategoryAttributeDefinitionAsync(int categoryId, int id, UpdateCategoryAttributeDefinitionDto request)
    {
        var row = await _unitOfWork.CategoryAttributeDefinitions.GetActiveWithAttributeDefinitionAsync(categoryId, id, trackChanges: true);
        if (row is null) throw new KeyNotFoundException($"Category attribute with ID {id} not found.");

        row.IsRequired = request.IsRequired;
        row.SortOrder = request.SortOrder;
        row.IsVisibleOnProductPage = request.IsVisibleOnProductPage;
        row.IsFilterable = request.IsFilterable;
        await _unitOfWork.SaveChangesAsync();
        await ReferenceCacheHelper.InvalidateCategoryAttributeDefinitionsAsync(_memoryCache, _cacheService);

        return ToCategoryAttributeDefinitionDto(row);
    }

    public async Task RemoveCategoryAttributeDefinitionAsync(int categoryId, int id)
    {
        var row = await _unitOfWork.CategoryAttributeDefinitions.GetActiveByIdAsync(categoryId, id, trackChanges: true);
        if (row is null) throw new KeyNotFoundException($"Category attribute with ID {id} not found.");

        row.IsDeleted = true;
        await _unitOfWork.SaveChangesAsync();
        await ReferenceCacheHelper.InvalidateCategoryAttributeDefinitionsAsync(_memoryCache, _cacheService);
    }

    public async Task<IReadOnlyList<ResolvedCategoryAttributeDto>> BulkSyncCategoryAttributesAsync(
        int categoryId,
        BulkSyncCategoryAttributesRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var preparedItems = PrepareBulkItems(request.Items);

        var synced = await _unitOfWork.ExecuteInTransactionAsync<IReadOnlyList<ResolvedCategoryAttributeDto>>(async ct =>
        {
            var ancestorIds = await _unitOfWork.Categories.GetCategoryAndAncestorIdsAsync(categoryId, ct);
            if (ancestorIds.Count == 0)
                throw new KeyNotFoundException($"Category with ID {categoryId} not found.");

            if (preparedItems.Count == 0)
                return Array.Empty<ResolvedCategoryAttributeDto>();

            var allAttributes = await _unitOfWork.AttributeDefinitions.GetAllActiveTrackedWithOptionsAsync(ct);
            var resolvedPairs = new List<(PreparedBulkAttributeItem Item, AttributeDefinition Attribute)>(preparedItems.Count);

            foreach (var item in preparedItems)
            {
                var attribute = FindMatchingAttribute(allAttributes, item);
                if (attribute is null)
                {
                    attribute = new AttributeDefinition
                    {
                        Code = item.NormalizedCode,
                        Name = item.TrimmedName,
                        DataType = item.ParsedDataType,
                        Unit = item.TrimmedUnit,
                        IsFilterable = item.Source.IsFilterable,
                        IsSearchable = item.Source.IsSearchable,
                        IsComparable = item.Source.IsComparable,
                        IsRequired = item.Source.IsRequired,
                        SortOrder = item.Source.SortOrder,
                        Options = new List<AttributeOption>()
                    };

                    await _unitOfWork.AttributeDefinitions.AddAsync(attribute);
                    allAttributes.Add(attribute);
                }
                else if (string.IsNullOrWhiteSpace(attribute.Unit) && !string.IsNullOrWhiteSpace(item.TrimmedUnit))
                {
                    attribute.Unit = item.TrimmedUnit;
                }

                var supportsOptions =
                    item.ParsedDataType is AttributeDataType.Select or AttributeDataType.MultiSelect ||
                    attribute.DataType is AttributeDataType.Select or AttributeDataType.MultiSelect;

                if (supportsOptions && item.OptionValues.Count > 0)
                {
                    attribute.Options ??= new List<AttributeOption>();
                    var existingOptionKeys = attribute.Options
                        .Where(o => !o.IsDeleted && !string.IsNullOrWhiteSpace(o.Value))
                        .Select(o => NormalizeComparisonKey(o.Value))
                        .ToHashSet(StringComparer.Ordinal);

                    var nextOptionSort = attribute.Options
                        .Where(o => !o.IsDeleted)
                        .Select(o => o.SortOrder)
                        .DefaultIfEmpty(0)
                        .Max() + 1;

                    foreach (var optVal in item.OptionValues)
                    {
                        var optKey = NormalizeComparisonKey(optVal);
                        if (!string.IsNullOrEmpty(optKey) && existingOptionKeys.Add(optKey))
                        {
                            attribute.Options.Add(new AttributeOption
                            {
                                Value = optVal,
                                Label = optVal,
                                SortOrder = nextOptionSort++,
                                IsActive = true
                            });
                        }
                    }
                }

                resolvedPairs.Add((item, attribute));
            }

            await _unitOfWork.SaveChangesAsync();

            var existingAssignments = await _unitOfWork.CategoryAttributeDefinitions
                .GetActiveByCategoryIdsTrackedAsync(ancestorIds, ct);

            var results = new List<ResolvedCategoryAttributeDto>(resolvedPairs.Count);
            var seenAttributeIds = new HashSet<int>();

            foreach (var (item, attribute) in resolvedPairs)
            {
                var assignment = existingAssignments
                    .FirstOrDefault(ca => ca.AttributeDefinitionId == attribute.Id && ca.CategoryId == categoryId)
                    ?? existingAssignments.FirstOrDefault(ca => ca.AttributeDefinitionId == attribute.Id);

                if (assignment is null)
                {
                    assignment = new CategoryAttributeDefinition
                    {
                        CategoryId = categoryId,
                        AttributeDefinitionId = attribute.Id,
                        IsRequired = item.Source.IsRequired,
                        IsFilterable = item.Source.IsFilterable,
                        SortOrder = item.Source.SortOrder,
                        IsVisibleOnProductPage = true
                    };

                    await _unitOfWork.CategoryAttributeDefinitions.AddAsync(assignment);
                    existingAssignments.Add(assignment);
                }

                if (seenAttributeIds.Add(attribute.Id))
                {
                    results.Add(BuildResolvedDtoPlaceholder(assignment, attribute, categoryId));
                }
            }

            await _unitOfWork.SaveChangesAsync();

            // Populate newly generated CategoryAttributeDefinition IDs and final option IDs
            foreach (var dto in results)
            {
                var finalAssignment = existingAssignments
                    .FirstOrDefault(ca => ca.AttributeDefinitionId == dto.AttributeDefinitionId && ca.CategoryId == categoryId)
                    ?? existingAssignments.First(ca => ca.AttributeDefinitionId == dto.AttributeDefinitionId);

                dto.Id = finalAssignment.Id;
                dto.CategoryId = finalAssignment.CategoryId;
                dto.IsInherited = finalAssignment.CategoryId != categoryId;
            }

            return results;
        }, cancellationToken);

        await ReferenceCacheHelper.InvalidateAttributeDefinitionsAsync(_memoryCache, _cacheService);
        return synced;
    }

    public async Task<IEnumerable<CategoryAttributeDto>> GetAllAttributesAsync()
    {
        var attributes = await _unitOfWork.CategoryAttributes.GetAllAsync(a => !a.IsDeleted);
        return _mapper.Map<IEnumerable<CategoryAttributeDto>>(attributes);
    }

    public async Task<CategoryAttributeDto> GetAttributeByIdAsync(int id)
    {
        var attribute = await _unitOfWork.CategoryAttributes.GetSingleAsync(a => a.Id == id && !a.IsDeleted);
        if (attribute == null) throw new KeyNotFoundException($"Attribute with ID {id} not found.");
        return _mapper.Map<CategoryAttributeDto>(attribute);
    }

    public async Task<CategoryAttributeDto> AddAttributeAsync(CategoryAttributeDto attributeDto)
    {
        var attribute = _mapper.Map<CategoryAttribute>(attributeDto);
        await _unitOfWork.CategoryAttributes.AddAsync(attribute);
        await _unitOfWork.SaveChangesAsync();

        return _mapper.Map<CategoryAttributeDto>(attribute);
    }

    public async Task UpdateAttributeAsync(CategoryAttributeDto attributeDto)
    {
        var attribute = await _unitOfWork.CategoryAttributes.GetSingleAsync(a => a.Id == attributeDto.Id && !a.IsDeleted);
        if (attribute == null) throw new KeyNotFoundException($"Attribute with ID {attributeDto.Id} not found.");
        _mapper.Map(attributeDto, attribute);
        await _unitOfWork.CategoryAttributes.UpdateAsync(attribute);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteAttributeAsync(int id)
    {
        var attribute = await _unitOfWork.CategoryAttributes.GetSingleAsync(a => a.Id == id && !a.IsDeleted);
        if (attribute is null) throw new KeyNotFoundException($"Attribute with ID {id} not found.");

        attribute.IsDeleted = true;
        await _unitOfWork.CategoryAttributes.UpdateAsync(attribute);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<CategoryAttributeDto>> SearchAttributesByCategoryIdAsync(int categoryId)
    {
        var attributes = await _unitOfWork.CategoryAttributes.GetByCategoryIdAsync(categoryId);
        return _mapper.Map<IEnumerable<CategoryAttributeDto>>(attributes);
    }

    public async Task<IEnumerable<CategoryAttributeDto>> SearchAttributesByKeyAsync(string key)
    {
        var attributes = await _unitOfWork.CategoryAttributes.SearchByKeyAsync(key);
        return _mapper.Map<IEnumerable<CategoryAttributeDto>>(attributes);
    }

    private static CategoryAttributeDefinitionDto ToCategoryAttributeDefinitionDto(CategoryAttributeDefinition categoryAttribute) => new()
    {
        Id = categoryAttribute.Id,
        CategoryId = categoryAttribute.CategoryId,
        AttributeDefinitionId = categoryAttribute.AttributeDefinitionId,
        IsRequired = categoryAttribute.IsRequired,
        SortOrder = categoryAttribute.SortOrder,
        IsVisibleOnProductPage = categoryAttribute.IsVisibleOnProductPage,
        IsFilterable = categoryAttribute.IsFilterable,
        AttributeDefinition = categoryAttribute.AttributeDefinition is null ? null : new AttributeDefinitionDto
        {
            Id = categoryAttribute.AttributeDefinition.Id,
            Code = categoryAttribute.AttributeDefinition.Code,
            Name = categoryAttribute.AttributeDefinition.Name,
            DataType = categoryAttribute.AttributeDefinition.DataType,
            Unit = categoryAttribute.AttributeDefinition.Unit,
            IsFilterable = categoryAttribute.AttributeDefinition.IsFilterable,
            IsSearchable = categoryAttribute.AttributeDefinition.IsSearchable,
            IsComparable = categoryAttribute.AttributeDefinition.IsComparable,
            IsRequired = categoryAttribute.AttributeDefinition.IsRequired,
            IsVariantAttribute = categoryAttribute.AttributeDefinition.IsVariantAttribute,
            SortOrder = categoryAttribute.AttributeDefinition.SortOrder,
            ValidationRegex = categoryAttribute.AttributeDefinition.ValidationRegex,
            MinValue = categoryAttribute.AttributeDefinition.MinValue,
            MaxValue = categoryAttribute.AttributeDefinition.MaxValue,
            Options = categoryAttribute.AttributeDefinition.Options?
                .Where(o => !o.IsDeleted)
                .OrderBy(o => o.SortOrder)
                .Select(o => new AttributeOptionDto
                {
                    Id = o.Id,
                    AttributeDefinitionId = o.AttributeDefinitionId,
                    Value = o.Value,
                    Label = o.Label,
                    SortOrder = o.SortOrder,
                    IsActive = o.IsActive
                }).ToList() ?? new List<AttributeOptionDto>()
        }
    };

    private sealed record PreparedBulkAttributeItem(
        UpsertCategoryAttributeItemDto Source,
        string NormalizedCode,
        string TrimmedName,
        string NormalizedNameKey,
        AttributeDataType ParsedDataType,
        string? TrimmedUnit,
        IReadOnlyList<string> OptionValues);

    private static List<PreparedBulkAttributeItem> PrepareBulkItems(List<UpsertCategoryAttributeItemDto>? items)
    {
        if (items is null || items.Count == 0)
            return new List<PreparedBulkAttributeItem>();

        var prepared = new List<PreparedBulkAttributeItem>(items.Count);
        foreach (var item in items)
        {
            if (item is null)
                throw new ArgumentException("Attribute item cannot be null.");

            if (string.IsNullOrWhiteSpace(item.Code))
                throw new ArgumentException("Attribute code is required.");

            if (string.IsNullOrWhiteSpace(item.Name))
                throw new ArgumentException("Attribute name is required.");

            var normalizedCode = NormalizeAttributeCode(item.Code);
            var trimmedName = Truncate(item.Name.Trim(), 200);
            var normalizedNameKey = NormalizeComparisonKey(trimmedName);
            var parsedDataType = ParseAttributeDataType(item.DataType);
            var trimmedUnit = string.IsNullOrWhiteSpace(item.Unit) ? null : Truncate(item.Unit.Trim(), 50);

            var options = new List<string>();
            if (item.EnsureOptionValues is { Count: > 0 })
            {
                var seenOpts = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rawOpt in item.EnsureOptionValues)
                {
                    if (string.IsNullOrWhiteSpace(rawOpt))
                        continue;

                    var cleanOpt = Truncate(rawOpt.Trim(), 200);
                    if (seenOpts.Add(NormalizeComparisonKey(cleanOpt)))
                    {
                        options.Add(cleanOpt);
                    }
                }
            }

            prepared.Add(new PreparedBulkAttributeItem(
                item,
                normalizedCode,
                trimmedName,
                normalizedNameKey,
                parsedDataType,
                trimmedUnit,
                options));
        }

        return prepared;
    }

    private static AttributeDefinition? FindMatchingAttribute(
        List<AttributeDefinition> attributes,
        PreparedBulkAttributeItem item)
    {
        return attributes.FirstOrDefault(a =>
                   !a.IsDeleted &&
                   a.DataType == item.ParsedDataType &&
                   string.Equals(a.Code, item.NormalizedCode, StringComparison.OrdinalIgnoreCase))
               ?? attributes.FirstOrDefault(a =>
                   !a.IsDeleted &&
                   a.DataType == item.ParsedDataType &&
                   string.Equals(NormalizeComparisonKey(a.Name), item.NormalizedNameKey, StringComparison.Ordinal))
               ?? attributes.FirstOrDefault(a =>
                   !a.IsDeleted &&
                   string.Equals(a.Code, item.NormalizedCode, StringComparison.OrdinalIgnoreCase))
               ?? attributes.FirstOrDefault(a =>
                   !a.IsDeleted &&
                   string.Equals(NormalizeComparisonKey(a.Name), item.NormalizedNameKey, StringComparison.Ordinal));
    }

    private static ResolvedCategoryAttributeDto BuildResolvedDtoPlaceholder(
        CategoryAttributeDefinition assignment,
        AttributeDefinition attribute,
        int targetCategoryId)
    {
        var optionDtos = (attribute.Options ?? Array.Empty<AttributeOption>())
            .Where(o => !o.IsDeleted)
            .OrderBy(o => o.SortOrder)
            .ThenBy(o => o.Id)
            .Select(o => new AttributeOptionDto
            {
                Id = o.Id,
                AttributeDefinitionId = attribute.Id,
                Value = o.Value,
                Label = o.Label ?? o.Value,
                SortOrder = o.SortOrder,
                IsActive = o.IsActive
            })
            .ToList();

        var optionIdsByValue = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var opt in optionDtos)
        {
            if (!string.IsNullOrWhiteSpace(opt.Value) && !optionIdsByValue.ContainsKey(opt.Value))
            {
                optionIdsByValue[opt.Value] = opt.Id;
            }
        }

        var attributeDto = new AttributeDefinitionDto
        {
            Id = attribute.Id,
            Code = attribute.Code,
            Name = attribute.Name,
            DataType = attribute.DataType,
            Unit = attribute.Unit,
            IsFilterable = attribute.IsFilterable,
            IsSearchable = attribute.IsSearchable,
            IsComparable = attribute.IsComparable,
            IsRequired = attribute.IsRequired,
            IsVariantAttribute = attribute.IsVariantAttribute,
            SortOrder = attribute.SortOrder,
            ValidationRegex = attribute.ValidationRegex,
            MinValue = attribute.MinValue,
            MaxValue = attribute.MaxValue,
            Options = optionDtos,
            CategoryId = assignment.CategoryId
        };

        return new ResolvedCategoryAttributeDto
        {
            Id = assignment.Id,
            CategoryId = assignment.CategoryId,
            AttributeDefinitionId = attribute.Id,
            Code = attribute.Code,
            Name = attribute.Name,
            DataType = attribute.DataType,
            Unit = attribute.Unit,
            IsRequired = assignment.IsRequired,
            IsFilterable = assignment.IsFilterable,
            IsSearchable = attribute.IsSearchable,
            IsComparable = attribute.IsComparable,
            IsVisibleOnProductPage = assignment.IsVisibleOnProductPage,
            SortOrder = assignment.SortOrder,
            IsInherited = assignment.CategoryId != targetCategoryId,
            Options = optionDtos,
            AttributeOptionIds = optionDtos.Select(o => o.Id).ToList(),
            OptionIdsByValue = optionIdsByValue,
            AttributeDefinition = attributeDto
        };
    }

    private static string NormalizeAttributeCode(string code)
    {
        var normalized = code.Trim().ToLowerInvariant();
        if (normalized.Length <= 100)
            return normalized;

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
        return $"{normalized[..91]}_{hash[..8]}";
    }

    private static string NormalizeComparisonKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var unified = text.Trim()
            .Replace('ي', 'ی')
            .Replace('ك', 'ک')
            .Replace('\u200C', ' ');

        return Regex.Replace(unified, @"\s+", " ").ToLowerInvariant();
    }

    private static AttributeDataType ParseAttributeDataType(string? rawDataType)
    {
        if (string.IsNullOrWhiteSpace(rawDataType))
            return AttributeDataType.String;

        var cleaned = rawDataType.Trim().Replace("_", string.Empty).Replace("-", string.Empty);
        if (Enum.TryParse<AttributeDataType>(cleaned, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(typeof(AttributeDataType), parsed))
        {
            return parsed;
        }

        return cleaned.ToLowerInvariant() switch
        {
            "text" => AttributeDataType.String,
            "int" => AttributeDataType.Integer,
            "number" or "float" or "double" => AttributeDataType.Decimal,
            "bool" => AttributeDataType.Boolean,
            "singleselect" => AttributeDataType.Select,
            _ => throw new ArgumentException($"Unsupported attribute dataType '{rawDataType}'.")
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
