namespace Application.Services;

public sealed class FinanceService : IFinanceService
{
    private const string RevenueAccountCode = "4000";
    private const string ContraRevenueAccountCode = "4100";
    private const string ExpenseAccountCode = "5000";
    private const string CogsAccountCode = "5300";
    private const string InventoryAccountCode = "1300";
    private const string CashAccountCode = "1100";
    private const string TransactionSequenceType = "FT";
    private const string JournalSequenceType = "JE";
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserService? _currentUserService;

    public FinanceService(IUnitOfWork unitOfWork, ICurrentUserService? currentUserService = null)
    {
        _unitOfWork = unitOfWork;
        _currentUserService = currentUserService;
    }

    private string ResolveCurrentUserId(string? explicitUserId = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitUserId)) return explicitUserId.Trim();
        var userId = _currentUserService?.UserId;
        return string.IsNullOrWhiteSpace(userId) ? "System" : userId.Trim();
    }

    public Task EnsureDefaultsAsync(CancellationToken cancellationToken = default) =>
        _unitOfWork.Finance.EnsureDefaultsSeededAsync(FinanceDefaults.TenantId, forceVerify: true, cancellationToken);

    private Task EnsureDefaultsForTenantAsync(string tenantId, CancellationToken cancellationToken) =>
        _unitOfWork.Finance.EnsureDefaultsSeededAsync(
            string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim(),
            forceVerify: false,
            cancellationToken);

    // Branches
    public async Task<IReadOnlyList<FinanceBranchDto>> GetBranchesAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.FinanceBranches
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .Select(x => new FinanceBranchDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                Name = x.Name,
                Code = x.Code,
                Type = x.Type,
                City = x.City,
                ManagerUserId = x.ManagerUserId,
                IsActive = x.IsActive
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<FinanceBranchDto> CreateBranchAsync(CreateFinanceBranchDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Branch name is required.");
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("Branch code is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var code = request.Code.Trim().ToUpperInvariant();

        if (await _unitOfWork.Finance.FinanceBranches.AnyAsync(x => x.TenantId == tenantId && x.Code == code && !x.IsDeleted, cancellationToken))
        {
            throw new InvalidOperationException($"Branch with code '{code}' already exists.");
        }

        var branch = new FinanceBranch
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            Code = code,
            City = request.City?.Trim(),
            ManagerUserId = request.Manager?.Trim(),
            IsActive = request.IsActive,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            branch.Type = ParseBranchType(request.Type);
        }

        await _unitOfWork.Finance.AddBranchAsync(branch, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new FinanceBranchDto
        {
            Id = branch.Id,
            TenantId = branch.TenantId,
            Name = branch.Name,
            Code = branch.Code,
            Type = branch.Type,
            City = branch.City,
            ManagerUserId = branch.ManagerUserId,
            IsActive = branch.IsActive
        };
    }

    public async Task<FinanceBranchDto?> UpdateBranchAsync(string id, UpdateFinanceBranchDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var branch = await _unitOfWork.Finance.GetBranchForUpdateAsync(id, tenantId, cancellationToken);
        if (branch is null) return null;

        if (!string.IsNullOrWhiteSpace(request.Name)) branch.Name = request.Name.Trim();
        if (!string.IsNullOrWhiteSpace(request.Code)) branch.Code = request.Code.Trim().ToUpperInvariant();
        if (request.City != null) branch.City = request.City.Trim();
        if (request.Manager != null) branch.ManagerUserId = request.Manager.Trim();
        if (request.IsActive.HasValue) branch.IsActive = request.IsActive.Value;
        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            branch.Type = ParseBranchType(request.Type);
        }

        branch.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        return new FinanceBranchDto
        {
            Id = branch.Id,
            TenantId = branch.TenantId,
            Name = branch.Name,
            Code = branch.Code,
            Type = branch.Type,
            City = branch.City,
            ManagerUserId = branch.ManagerUserId,
            IsActive = branch.IsActive
        };
    }

    // Accounts
    public async Task<IReadOnlyList<FinanceAccountDto>> GetAccountsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.FinanceAccounts
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && (branchId == null || x.BranchId == branchId))
            .OrderBy(x => x.BranchId).ThenBy(x => x.Name)
            .Select(x => new FinanceAccountDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                BranchId = x.BranchId,
                LedgerAccountId = x.LedgerAccountId,
                Name = x.Name,
                Type = x.Type,
                Currency = x.Currency,
                CurrentBalance = x.CurrentBalance,
                BankName = x.BankName,
                AccountNumber = x.AccountNumberMasked,
                IsActive = x.IsActive
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<FinanceAccountDto> CreateAccountAsync(CreateFinanceAccountDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Account name is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        string ledgerAccountId = request.LedgerAccountId ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ledgerAccountId))
        {
            ledgerAccountId = await _unitOfWork.Finance.ChartOfAccounts
                .Where(x => x.TenantId == tenantId && x.Code == CashAccountCode)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
        }

        var accountDto = new FinanceAccountDto
        {
            Type = request.Type switch
            {
                "cash" => FinanceAccountType.Cash,
                "bank" => FinanceAccountType.Bank,
                "gateway" => FinanceAccountType.PaymentGateway,
                "wallet" => FinanceAccountType.DigitalWallet,
                "petty_cash" => FinanceAccountType.PettyCash,
                _ => FinanceAccountType.Bank
            }
        };

        var currency = FinanceMoney.ParseCurrency(request.Currency, FinanceCurrency.IRR);

        var account = new FinanceAccount
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            BranchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId,
            LedgerAccountId = ledgerAccountId,
            Name = request.Name.Trim(),
            AccountNumberMasked = request.AccountNumber?.Trim(),
            Type = accountDto.Type,
            Currency = currency,
            CurrentBalance = FinanceMoney.NormalizeSigned(request.Balance, currency),
            IsActive = request.IsActive,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        await _unitOfWork.Finance.AddFinanceAccountAsync(account, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new FinanceAccountDto
        {
            Id = account.Id,
            TenantId = account.TenantId,
            BranchId = account.BranchId,
            LedgerAccountId = account.LedgerAccountId,
            Name = account.Name,
            AccountNumber = account.AccountNumberMasked,
            Type = account.Type,
            Currency = account.Currency,
            CurrentBalance = account.CurrentBalance,
            IsActive = account.IsActive
        };
    }

    // Chart of Accounts
    public async Task<IReadOnlyList<ChartOfAccountDto>> GetChartOfAccountsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var lineAggs = await _unitOfWork.Finance.JournalEntryLines
            .Where(l => !l.IsDeleted && _unitOfWork.Finance.JournalEntries.Any(j =>
                j.Id == l.JournalEntryId
                && j.TenantId == tenantId
                && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                && !j.IsDeleted))
            .GroupBy(l => l.LedgerAccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                TotalDebit = g.Sum(x => x.DebitAmount),
                TotalCredit = g.Sum(x => x.CreditAmount)
            })
            .ToDictionaryAsync(x => x.AccountId, cancellationToken);

        return accounts.Select(x =>
        {
            lineAggs.TryGetValue(x.Id, out var aggs);
            var debit = aggs?.TotalDebit ?? 0m;
            var credit = aggs?.TotalCredit ?? 0m;
            var balance = x.NormalBalance == LedgerAccountNormalBalance.Debit ? (debit - credit) : (credit - debit);

            return new ChartOfAccountDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                Code = x.Code,
                Name = x.Name,
                Type = x.Type,
                NormalBalance = x.NormalBalance,
                ParentAccountId = x.ParentAccountId,
                IsPostingAllowed = x.IsPostingAllowed,
                IsSystemAccount = x.IsSystemAccount,
                IsActive = x.IsActive,
                Debit = debit,
                Credit = credit,
                Balance = balance
            };
        }).ToList();
    }

    public async Task<ChartOfAccountDto> CreateChartOfAccountAsync(CreateChartOfAccountDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("Account code is required.");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Account name is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        var code = request.Code.Trim();

        if (await _unitOfWork.Finance.ChartOfAccounts.AnyAsync(x => x.TenantId == tenantId && x.Code == code && !x.IsDeleted, cancellationToken))
        {
            throw new InvalidOperationException($"Chart of account with code '{code}' already exists.");
        }

        var coaDto = new ChartOfAccountDto { Nature = request.Nature };
        var account = new ChartOfAccount
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = code,
            Name = request.Name.Trim(),
            Type = coaDto.Type,
            NormalBalance = coaDto.NormalBalance,
            ParentAccountId = string.IsNullOrWhiteSpace(request.ParentId) ? null : request.ParentId,
            IsPostingAllowed = true,
            IsSystemAccount = false,
            IsActive = request.IsActive,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        await _unitOfWork.Finance.AddChartOfAccountAsync(account, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new ChartOfAccountDto
        {
            Id = account.Id,
            TenantId = account.TenantId,
            Code = account.Code,
            Name = account.Name,
            Type = account.Type,
            NormalBalance = account.NormalBalance,
            ParentAccountId = account.ParentAccountId,
            IsPostingAllowed = account.IsPostingAllowed,
            IsSystemAccount = account.IsSystemAccount,
            IsActive = account.IsActive
        };
    }

    // Cost Centers
    public async Task<IReadOnlyList<CostCenterDto>> GetCostCentersAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.CostCenters
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .Select(x => new CostCenterDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                Code = x.Code,
                Name = x.Name,
                BranchId = x.BranchId,
                IsActive = x.IsActive
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<CostCenterDto> CreateCostCenterAsync(CreateCostCenterDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("Cost center code is required.");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Cost center name is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        var code = request.Code.Trim();

        if (await _unitOfWork.Finance.CostCenters.AnyAsync(x => x.TenantId == tenantId && x.Code == code && !x.IsDeleted, cancellationToken))
        {
            throw new InvalidOperationException($"Cost center with code '{code}' already exists.");
        }

        var cc = new CostCenter
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = code,
            Name = request.Name.Trim(),
            BranchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId,
            IsActive = request.IsActive,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        await _unitOfWork.Finance.AddCostCenterAsync(cc, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new CostCenterDto
        {
            Id = cc.Id,
            TenantId = cc.TenantId,
            Code = cc.Code,
            Name = cc.Name,
            BranchId = cc.BranchId,
            IsActive = cc.IsActive
        };
    }

    // Journal Entries (Double Entry Bookkeeping)
    public async Task<PagedResult<JournalEntryDto>> GetJournalEntriesAsync(JournalEntryQueryParams query, CancellationToken cancellationToken = default)
    {
        var pageIndex = query.PageIndex ?? 1;
        var pageSize = query.PageSize ?? 20;
        if (pageIndex < 1) pageIndex = 1;
        if (pageSize < 1) pageSize = 20;

        var q = _unitOfWork.Finance.JournalEntries
            .Where(x => x.TenantId == query.TenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.BranchId) && query.BranchId != "all")
        {
            q = q.Where(x => x.BranchId == query.BranchId);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToLower();
            q = q.Where(x => x.JournalNumber.ToLower().Contains(s) || (x.Description != null && x.Description.ToLower().Contains(s)));
        }

        var totalCount = await q.CountAsync(cancellationToken);

        var entries = await q
            .OrderByDescending(x => x.AccountingDate)
            .ThenByDescending(x => x.CreatedTime)
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                Entry = x,
                Lines = _unitOfWork.Finance.JournalEntryLines
                    .Where(l => l.JournalEntryId == x.Id && !l.IsDeleted)
                    .Select(l => new JournalEntryLineDto
                    {
                        Id = l.Id,
                        AccountId = l.LedgerAccountId,
                        AccountCode = _unitOfWork.Finance.ChartOfAccounts.Where(a => a.Id == l.LedgerAccountId).Select(a => a.Code).FirstOrDefault(),
                        AccountName = _unitOfWork.Finance.ChartOfAccounts.Where(a => a.Id == l.LedgerAccountId).Select(a => a.Name).FirstOrDefault(),
                        CostCenterId = l.CostCenterId,
                        CostCenterName = l.CostCenterId != null ? _unitOfWork.Finance.CostCenters.Where(c => c.Id == l.CostCenterId).Select(c => c.Name).FirstOrDefault() : null,
                        Debit = l.DebitAmount,
                        Credit = l.CreditAmount,
                        Description = l.Description
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        var items = entries.Select(e => new JournalEntryDto
        {
            Id = e.Entry.Id,
            EntryNumber = e.Entry.JournalNumber,
            Date = e.Entry.AccountingDate.ToString("o"),
            Description = e.Entry.Description ?? string.Empty,
            BranchId = e.Entry.BranchId,
            Status = FormatJournalStatus(e.Entry.Status),
            TotalDebit = e.Lines.Sum(l => l.Debit),
            TotalCredit = e.Lines.Sum(l => l.Credit),
            Lines = e.Lines,
            CreatedBy = e.Entry.PostedBy,
            ApprovedBy = e.Entry.PostedBy,
            ReversalOfJournalEntryId = e.Entry.ReversalOfJournalEntryId,
            CreatedAt = e.Entry.CreatedTime.ToString("o")
        }).ToList();

        return new PagedResult<JournalEntryDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageIndex = pageIndex,
            PageSize = pageSize
        };
    }

    public async Task<JournalEntryDto> CreateJournalEntryAsync(CreateJournalEntryDto request, CancellationToken cancellationToken = default)
    {
        return await CreateJournalEntryCoreAsync(
            request,
            FinanceSourceDocumentType.ManualJournal,
            sourceDocumentId: null,
            explicitUserId: null,
            cancellationToken);
    }

    private async Task<JournalEntryDto> CreateJournalEntryCoreAsync(
        CreateJournalEntryDto request,
        FinanceSourceDocumentType sourceDocumentType,
        string? sourceDocumentId,
        string? explicitUserId,
        CancellationToken cancellationToken)
    {
        if (request.Lines == null || request.Lines.Count < 2)
        {
            throw new InvalidOperationException("Double-entry bookkeeping requires at least 2 journal lines.");
        }

        var normalizedLineAmounts = new List<(CreateJournalEntryLineDto Line, decimal Debit, decimal Credit)>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.AccountId))
            {
                throw new ArgumentException("Each journal line must specify a ledger account.");
            }
            if (line.Debit < 0m || line.Credit < 0m)
            {
                throw new ArgumentException("Journal line debit and credit amounts cannot be negative.");
            }
            if (line.Debit > 0m && line.Credit > 0m)
            {
                throw new ArgumentException("A journal line cannot have both a debit and a credit amount greater than zero.");
            }
            if (line.Debit <= 0m && line.Credit <= 0m)
            {
                throw new ArgumentException("Each journal line must specify either a debit or credit amount.");
            }

            var canonicalDebit = line.Debit > 0m
                ? FinanceMoney.ToCanonical(FinanceMoney.Normalize(line.Debit, request.Currency), request.Currency)
                : 0m;
            var canonicalCredit = line.Credit > 0m
                ? FinanceMoney.ToCanonical(FinanceMoney.Normalize(line.Credit, request.Currency), request.Currency)
                : 0m;

            normalizedLineAmounts.Add((line, canonicalDebit, canonicalCredit));
        }

        var totalDebit = normalizedLineAmounts.Sum(x => x.Debit);
        var totalCredit = normalizedLineAmounts.Sum(x => x.Credit);

        if (totalDebit <= 0m || totalCredit <= 0m || totalDebit != totalCredit)
        {
            throw new InvalidOperationException($"Journal entry must be balanced. Total Debit ({totalDebit}) != Total Credit ({totalCredit}).");
        }

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var branchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId.Trim();
        var accountingDate = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Date) && DateTime.TryParse(request.Date, out var parsedDate))
        {
            accountingDate = parsedDate;
        }

        var postedBy = ResolveCurrentUserId(explicitUserId);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            await EnsureAccountingPeriodOpenAsync(tenantId, accountingDate, ct);

            var ledgerAccountIds = normalizedLineAmounts.Select(x => x.Line.AccountId.Trim()).Distinct(StringComparer.Ordinal).ToList();
            var chartAccounts = await _unitOfWork.Finance.ChartOfAccounts
                .Where(a => a.TenantId == tenantId && ledgerAccountIds.Contains(a.Id) && !a.IsDeleted)
                .ToDictionaryAsync(a => a.Id, StringComparer.Ordinal, ct);

            var journalNumber = !string.IsNullOrWhiteSpace(request.EntryNumber)
                ? request.EntryNumber.Trim()
                : await NextJournalNumberAsync(tenantId, ct);

            var now = DateTime.UtcNow;
            var journal = new JournalEntry
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                JournalNumber = journalNumber,
                AccountingDate = accountingDate,
                Status = JournalEntryStatus.Posted,
                SourceDocumentType = sourceDocumentType,
                SourceDocumentId = sourceDocumentId,
                BranchId = branchId,
                Description = request.Description,
                PostedOn = now,
                PostedBy = postedBy,
                CreatedTime = now,
                ModifiedTime = now
            };

            var lineDtos = new List<JournalEntryLineDto>();
            foreach (var (l, debit, credit) in normalizedLineAmounts)
            {
                var accountId = l.AccountId.Trim();
                if (!chartAccounts.TryGetValue(accountId, out var coa))
                {
                    throw new KeyNotFoundException($"Ledger account '{accountId}' was not found.");
                }
                if (!coa.IsActive)
                {
                    throw new InvalidOperationException($"Ledger account '{coa.Code} - {coa.Name}' is inactive and cannot accept postings.");
                }
                if (!coa.IsPostingAllowed)
                {
                    throw new InvalidOperationException($"Ledger account '{coa.Code} - {coa.Name}' does not allow direct postings.");
                }

                var lineEntity = new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = coa.Id,
                    CostCenterId = string.IsNullOrWhiteSpace(l.CostCenterId) ? null : l.CostCenterId.Trim(),
                    BranchId = journal.BranchId,
                    DebitAmount = debit,
                    CreditAmount = credit,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = l.Description,
                    CreatedTime = now,
                    ModifiedTime = now
                };
                journal.Lines.Add(lineEntity);

                await ApplyFinanceAccountDeltaForLedgerLineAsync(
                    tenantId,
                    coa,
                    journal.BranchId,
                    l.FinanceAccountId,
                    lineEntity.DebitAmount - lineEntity.CreditAmount,
                    ct);

                lineDtos.Add(new JournalEntryLineDto
                {
                    Id = lineEntity.Id,
                    AccountId = lineEntity.LedgerAccountId,
                    AccountCode = coa.Code,
                    AccountName = coa.Name,
                    CostCenterId = lineEntity.CostCenterId,
                    Debit = lineEntity.DebitAmount,
                    Credit = lineEntity.CreditAmount,
                    Description = lineEntity.Description
                });
            }

            await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

            return new JournalEntryDto
            {
                Id = journal.Id,
                EntryNumber = journal.JournalNumber,
                Date = journal.AccountingDate.ToString("o"),
                Description = journal.Description ?? string.Empty,
                BranchId = journal.BranchId,
                Status = FormatJournalStatus(journal.Status),
                TotalDebit = totalDebit,
                TotalCredit = totalCredit,
                Lines = lineDtos,
                CreatedBy = journal.PostedBy,
                ApprovedBy = journal.PostedBy,
                ReversalOfJournalEntryId = journal.ReversalOfJournalEntryId,
                CreatedAt = journal.CreatedTime.ToString("o")
            };
        }, cancellationToken);
    }

    public async Task<JournalEntryDto?> ReverseJournalEntryAsync(string id, string reason, string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Journal entry id is required.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reversal reason is required.");

        var actor = ResolveCurrentUserId(userId);
        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var reversalDate = DateTime.UtcNow;
            var reversal = await ReverseJournalEntryCoreAsync(
                id,
                reason.Trim(),
                actor,
                reversalDate,
                exactFinanceAccountId: null,
                ct);
            if (reversal is null) return null;

            await _unitOfWork.Finance.AddAuditLogAsync(new FinancialAuditLog
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = reversal.TenantId,
                EntityName = nameof(JournalEntry),
                EntityId = id,
                Action = "Reversed",
                AfterJson = $"{{\"reversalJournalEntryId\":\"{reversal.Id}\",\"reason\":\"{EscapeJson(reason.Trim())}\",\"userId\":\"{EscapeJson(actor)}\"}}",
                CreatedTime = reversalDate,
                ModifiedTime = reversalDate
            }, ct);

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return ToJournalEntryDto(reversal);
        }, cancellationToken);
    }

    // Accounting Periods
    public async Task<IReadOnlyList<AccountingPeriodDto>> GetAccountingPeriodsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        return await _unitOfWork.Finance.AccountingPeriods
            .Where(x => x.TenantId == normalizedTenantId && !x.IsDeleted)
            .OrderByDescending(x => x.StartsOn)
            .Select(x => ToAccountingPeriodDto(x))
            .ToListAsync(cancellationToken);
    }

    public async Task<AccountingPeriodDto> OpenAccountingPeriodAsync(CreateAccountingPeriodDto request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Accounting period name is required.");

        var startsOn = NormalizePeriodStart(request.StartsOn);
        var endsOn = NormalizePeriodEnd(request.EndsOn);
        if (endsOn < startsOn)
        {
            throw new ArgumentException("Accounting period end date must be on or after start date.");
        }

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var overlaps = await _unitOfWork.Finance.AccountingPeriods.AnyAsync(
            p => p.TenantId == tenantId && !p.IsDeleted && p.StartsOn <= endsOn && p.EndsOn >= startsOn,
            cancellationToken);
        if (overlaps)
        {
            throw new InvalidOperationException($"An accounting period already overlaps {startsOn:yyyy-MM-dd} to {endsOn:yyyy-MM-dd}.");
        }

        var now = DateTime.UtcNow;
        var period = new AccountingPeriod
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            StartsOn = startsOn,
            EndsOn = endsOn,
            Status = AccountingPeriodStatus.Open,
            IsClosed = false,
            CreatedTime = now,
            ModifiedTime = now
        };

        await _unitOfWork.Finance.AddAccountingPeriodAsync(period, cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        return ToAccountingPeriodDto(period);
    }

    public async Task<AccountingPeriodDto?> ReopenAccountingPeriodAsync(string id, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var period = await _unitOfWork.Finance.GetAccountingPeriodForUpdateAsync(id, normalizedTenantId, cancellationToken);
        if (period is null) return null;

        if (period.Status == AccountingPeriodStatus.Locked)
        {
            throw new InvalidOperationException($"Accounting period '{period.Name}' is permanently locked and cannot be reopened.");
        }

        period.Status = AccountingPeriodStatus.Open;
        period.IsClosed = false;
        period.ClosedOn = null;
        period.ClosedBy = null;
        period.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync();
        return ToAccountingPeriodDto(period);
    }

    public async Task<AccountingPeriodDto?> CloseAccountingPeriodAsync(string id, string? userId = null, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var period = await _unitOfWork.Finance.GetAccountingPeriodForUpdateAsync(id, normalizedTenantId, cancellationToken);
        if (period is null) return null;

        if (period.Status == AccountingPeriodStatus.Locked)
        {
            throw new InvalidOperationException($"Accounting period '{period.Name}' is locked and cannot be changed to Closed.");
        }

        var now = DateTime.UtcNow;
        period.Status = AccountingPeriodStatus.Closed;
        period.IsClosed = true;
        period.ClosedOn = now;
        period.ClosedBy = ResolveCurrentUserId(userId);
        period.ModifiedTime = now;

        await _unitOfWork.SaveChangesAsync();
        return ToAccountingPeriodDto(period);
    }

    public async Task<AccountingPeriodDto?> LockAccountingPeriodAsync(string id, string? userId = null, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var period = await _unitOfWork.Finance.GetAccountingPeriodForUpdateAsync(id, normalizedTenantId, cancellationToken);
        if (period is null) return null;

        var now = DateTime.UtcNow;
        var actor = ResolveCurrentUserId(userId);
        period.Status = AccountingPeriodStatus.Locked;
        period.IsClosed = true;
        period.ClosedOn ??= now;
        period.ClosedBy ??= actor;
        period.LockedOn = now;
        period.LockedBy = actor;
        period.ModifiedTime = now;

        await _unitOfWork.SaveChangesAsync();
        return ToAccountingPeriodDto(period);
    }

    // Trial Balance
    public async Task<IReadOnlyList<TrialBalanceItemDto>> GetTrialBalanceAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var queryLines = _unitOfWork.Finance.JournalEntryLines
            .Where(l => !l.IsDeleted && _unitOfWork.Finance.JournalEntries.Any(j =>
                j.Id == l.JournalEntryId
                && j.TenantId == tenantId
                && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                && !j.IsDeleted
                && (branchId == null || j.BranchId == branchId)));

        Dictionary<string, (decimal Debit, decimal Credit)> openingLines = new();
        if (from.HasValue)
        {
            var opList = await queryLines
                .Where(l => _unitOfWork.Finance.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.AccountingDate < from.Value))
                .GroupBy(l => l.LedgerAccountId)
                .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.DebitAmount), Credit = g.Sum(x => x.CreditAmount) })
                .ToListAsync(cancellationToken);
            openingLines = opList.ToDictionary(x => x.AccountId, x => (x.Debit, x.Credit));
        }

        var trList = await queryLines
            .Where(l => _unitOfWork.Finance.JournalEntries.Any(j => j.Id == l.JournalEntryId && (from == null || j.AccountingDate >= from.Value) && (to == null || j.AccountingDate <= to.Value)))
            .GroupBy(l => l.LedgerAccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.DebitAmount), Credit = g.Sum(x => x.CreditAmount) })
            .ToListAsync(cancellationToken);
        var turnoverLines = trList.ToDictionary(x => x.AccountId, x => (x.Debit, x.Credit));

        return accounts.Select(a =>
        {
            decimal opDebit = 0m, opCredit = 0m;
            if (openingLines.TryGetValue(a.Id, out var op))
            {
                opDebit = op.Debit;
                opCredit = op.Credit;
            }

            decimal tDebit = 0m, tCredit = 0m;
            if (turnoverLines.TryGetValue(a.Id, out var tr))
            {
                tDebit = tr.Debit;
                tCredit = tr.Credit;
            }

            var netDebit = (opDebit + tDebit) - (opCredit + tCredit);
            decimal closeDebit = 0m, closeCredit = 0m;
            if (netDebit >= 0) closeDebit = netDebit;
            else closeCredit = Math.Abs(netDebit);

            var coaDto = new ChartOfAccountDto { Code = a.Code, Type = a.Type };

            return new TrialBalanceItemDto
            {
                AccountCode = a.Code,
                AccountName = a.Name,
                Level = coaDto.Level,
                Nature = coaDto.Nature,
                OpeningDebit = opDebit,
                OpeningCredit = opCredit,
                TurnoverDebit = tDebit,
                TurnoverCredit = tCredit,
                ClosingDebit = closeDebit,
                ClosingCredit = closeCredit
            };
        }).ToList();
    }

    // Transactions
    public async Task<IReadOnlyList<FinancialTransactionDto>> GetTransactionsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, FinancialTransactionStatus? status = null, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.FinancialTransactions
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && (branchId == null || x.BranchId == branchId) && (status == null || x.Status == status))
            .OrderByDescending(x => x.TransactionDate)
            .ThenByDescending(x => x.CreatedTime)
            .Select(x => ToTransactionDto(x))
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<FinancialTransactionDto>> GetTransactionsPagedAsync(TransactionQueryParams query, CancellationToken cancellationToken = default)
    {
        var pageIndex = query.PageIndex ?? 1;
        var pageSize = query.PageSize ?? 10;
        if (pageIndex < 1) pageIndex = 1;
        if (pageSize < 1) pageSize = 10;

        var q = _unitOfWork.Finance.FinancialTransactions
            .Where(x => x.TenantId == query.TenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.BranchId) && query.BranchId != "all")
        {
            q = q.Where(x => x.BranchId == query.BranchId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) && query.Status != "all")
        {
            var parsedStatus = ParseTransactionStatus(query.Status);
            q = q.Where(x => x.Status == parsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(query.Type) && query.Type != "all")
        {
            var typeDto = new FinancialTransactionDto { Type = query.Type };
            if (typeDto.SourceDocumentType != FinanceSourceDocumentType.ManualJournal)
            {
                q = q.Where(x => x.SourceDocumentType == typeDto.SourceDocumentType);
            }
            else
            {
                q = q.Where(x => x.SourceDocumentType == FinanceSourceDocumentType.ManualJournal ||
                    (query.Type == "income_other" && x.Direction == FinanceTransactionDirection.Debit) ||
                    (query.Type == "expense" && x.Direction == FinanceTransactionDirection.Credit));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var s = query.Search.Trim().ToLower();
            q = q.Where(x => x.Code.ToLower().Contains(s) ||
                             (x.Description != null && x.Description.ToLower().Contains(s)) ||
                             (x.CounterpartyName != null && x.CounterpartyName.ToLower().Contains(s)));
        }

        var totalCount = await q.CountAsync(cancellationToken);

        q = query.SortBy switch
        {
            "date_asc" => q.OrderBy(x => x.TransactionDate).ThenBy(x => x.CreatedTime),
            "amount_asc" => q.OrderBy(x => x.Amount),
            "amount_desc" => q.OrderByDescending(x => x.Amount),
            _ => q.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedTime)
        };

        var items = await q
            .Skip((pageIndex - 1) * pageSize)
            .Take(pageSize)
            .Select(x => ToTransactionDto(x))
            .ToListAsync(cancellationToken);

        return new PagedResult<FinancialTransactionDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageIndex = pageIndex,
            PageSize = pageSize
        };
    }

    public async Task<FinancialTransactionDto> CreateTransactionAsync(CreateFinancialTransactionDto request, CancellationToken cancellationToken = default)
    {
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        request.TenantId = tenantId;
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var existing = await FindExistingTransactionByIdempotencyAsync(
                tenantId,
                request.IdempotencyKey,
                request.SourceDocumentType,
                request.SourceDocumentId,
                request.PaymentId,
                ct);
            if (existing is not null)
            {
                return ToTransactionDto(existing);
            }

            var tx = await BuildAndPostTransactionAsync(request, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return ToTransactionDto(tx);
        }, cancellationToken);
    }

    public async Task<FinancialTransactionDto?> UpdateTransactionAsync(string id, UpdateFinancialTransactionDto request, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, ct);
            if (tx is null) return null;
            if (tx.Status == FinancialTransactionStatus.Completed || tx.Status == FinancialTransactionStatus.Reversed)
            {
                throw new InvalidOperationException("Posted financial transactions cannot be edited; create a reversal instead.");
            }

            ValidateTransactionRequest(request);
            var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
            tx.SourceDocumentType = request.SourceDocumentType;
            tx.SourceDocumentId = NormalizeOptional(request.SourceDocumentId);
            tx.PaymentId = NormalizeOptional(request.PaymentId);
            tx.IdempotencyKey = NormalizeOptional(request.IdempotencyKey);
            tx.Direction = request.Direction;
            tx.Amount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);
            tx.Currency = FinanceMoney.CanonicalCurrency;
            tx.PaymentMethod = request.PaymentMethod;
            tx.FinanceAccountId = request.FinanceAccountId;
            tx.BranchId = request.BranchId;
            tx.CostCenterId = request.CostCenterId;
            tx.Category = request.Category;
            tx.CounterpartyId = request.CounterpartyId;
            tx.CounterpartyName = request.CounterpartyName;
            tx.Description = request.Description;
            if (request.TransactionDate.HasValue) tx.TransactionDate = request.TransactionDate.Value;
            else if (!string.IsNullOrWhiteSpace(request.Date) && DateTime.TryParse(request.Date, out var parsedDate)) tx.TransactionDate = parsedDate;

            tx.Status = request.Status ?? (request.AutoPost ? FinancialTransactionStatus.Completed : FinancialTransactionStatus.PendingApproval);
            tx.ModifiedTime = DateTime.UtcNow;

            if (tx.Status == FinancialTransactionStatus.Completed)
            {
                await PostTransactionAsync(tx, null, ct);
            }

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return ToTransactionDto(tx);
        }, cancellationToken);
    }

    public async Task<FinancialTransactionDto?> ApproveTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, ct);
            if (tx is null) return null;
            if (tx.Status != FinancialTransactionStatus.PendingApproval && tx.Status != FinancialTransactionStatus.Scheduled)
            {
                throw new InvalidOperationException("Only pending or scheduled transactions can be approved.");
            }

            tx.Status = FinancialTransactionStatus.Completed;
            tx.ApprovedBy = request.ApproverUserId;
            tx.ApprovedOn = DateTime.UtcNow;
            tx.ModifiedTime = DateTime.UtcNow;
            await _unitOfWork.Finance.AddApprovalLogAsync(CreateApprovalLog(tx, request, ApprovalDecision.Approved), ct);
            await PostTransactionAsync(tx, request.ApproverUserId, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return ToTransactionDto(tx);
        }, cancellationToken);
    }

    public async Task<FinancialTransactionDto?> RejectTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default)
    {
        var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, cancellationToken);
        if (tx is null) return null;
        if (tx.Status == FinancialTransactionStatus.Completed || tx.Status == FinancialTransactionStatus.Reversed)
        {
            throw new InvalidOperationException("Completed or reversed transactions cannot be rejected; create a reversal instead.");
        }
        tx.Status = FinancialTransactionStatus.Rejected;
        tx.ApprovedBy = request.ApproverUserId;
        tx.ApprovedOn = DateTime.UtcNow;
        tx.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.Finance.AddApprovalLogAsync(CreateApprovalLog(tx, request, ApprovalDecision.Rejected), cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        return ToTransactionDto(tx);
    }

    public async Task<FinancialTransactionDto?> ReverseTransactionAsync(string id, string reason, string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Transaction id is required.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reversal reason is required.");

        var actor = ResolveCurrentUserId(userId);
        var trimmedReason = reason.Trim();

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, ct);
            if (tx is null) return null;
            if (tx.Status == FinancialTransactionStatus.Reversed)
            {
                throw new InvalidOperationException("Financial transaction has already been reversed.");
            }
            if (tx.Status != FinancialTransactionStatus.Completed)
            {
                throw new InvalidOperationException("Only completed financial transactions can be reversed.");
            }

            var reversalDate = DateTime.UtcNow;
            await EnsureAccountingPeriodOpenAsync(tx.TenantId, reversalDate, ct);

            string? reversalJournalId = null;
            if (!string.IsNullOrEmpty(tx.JournalEntryId))
            {
                var reversalJournal = await ReverseJournalEntryCoreAsync(
                    tx.JournalEntryId,
                    trimmedReason,
                    actor,
                    reversalDate,
                    exactFinanceAccountId: tx.FinanceAccountId,
                    ct);
                reversalJournalId = reversalJournal?.Id;
            }
            else
            {
                var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(tx.FinanceAccountId, tx.TenantId, ct)
                    ?? throw new KeyNotFoundException($"Finance account '{tx.FinanceAccountId}' was not found.");
                var reversalSign = tx.Direction == FinanceTransactionDirection.Debit ? -1m : 1m;
                ApplyAccountBalanceDelta(financeAccount, reversalSign * tx.Amount, tx.Currency);
            }

            tx.Status = FinancialTransactionStatus.Reversed;
            tx.ModifiedTime = reversalDate;

            await _unitOfWork.Finance.AddAuditLogAsync(new FinancialAuditLog
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tx.TenantId,
                EntityName = nameof(FinancialTransaction),
                EntityId = tx.Id,
                Action = "Reversed",
                AfterJson = $"{{\"reversalJournalEntryId\":\"{EscapeJson(reversalJournalId ?? string.Empty)}\",\"reason\":\"{EscapeJson(trimmedReason)}\",\"userId\":\"{EscapeJson(actor)}\"}}",
                CreatedTime = reversalDate,
                ModifiedTime = reversalDate
            }, ct);

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return ToTransactionDto(tx);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FinancialApprovalLogDto>> GetApprovalLogsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.FinancialApprovalLogs
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderByDescending(x => x.DecisionDate)
            .Select(x => new FinancialApprovalLogDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                EntityName = x.EntityName,
                EntityId = x.EntityId,
                ApproverUserId = x.ApproverUserId,
                Decision = x.Decision,
                Note = x.Note,
                DecisionDate = x.DecisionDate,
                AmountThreshold = x.AmountThreshold
            })
            .ToListAsync(cancellationToken);
    }

    // Recurring Bills
    public async Task<IReadOnlyList<RecurringBillDto>> GetBillsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        return await _unitOfWork.Finance.RecurringFinancialObligations
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.NextDueDate)
            .Select(x => new RecurringBillDto
            {
                Id = x.Id,
                TenantId = x.TenantId,
                Name = x.Name,
                Category = x.Category,
                Amount = x.Amount,
                Currency = x.Currency,
                BranchId = x.BranchId,
                FinanceAccountId = x.FinanceAccountId,
                Cycle = x.Cycle,
                NextDueDate = x.NextDueDate,
                AutoPay = x.AutoPay,
                VendorName = x.VendorName,
                IsActive = x.IsActive
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<RecurringBillDto> CreateBillAsync(CreateRecurringBillDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Bill name is required.");
        if (request.Amount <= 0) throw new ArgumentException("Amount must be greater than zero.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var accId = string.IsNullOrWhiteSpace(request.AccountId) ? request.FinanceAccountId : request.AccountId;
        if (string.IsNullOrWhiteSpace(accId))
        {
            accId = await _unitOfWork.Finance.FinanceAccounts
                .Where(x => x.TenantId == tenantId && !x.IsDeleted)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken) ?? "default-cash";
        }

        var billDto = new RecurringBillDto { Cycle = RecurrenceCycle.Monthly };
        if (!string.IsNullOrWhiteSpace(request.Cycle)) billDto.Cycle = request.Cycle switch
        {
            "weekly" => RecurrenceCycle.Weekly,
            "monthly" => RecurrenceCycle.Monthly,
            "quarterly" => RecurrenceCycle.Quarterly,
            "yearly" => RecurrenceCycle.Yearly,
            _ => RecurrenceCycle.Monthly
        };

        DateTime nextDue = DateTime.UtcNow.AddMonths(1);
        if (!string.IsNullOrWhiteSpace(request.NextDueDate) && DateTime.TryParse(request.NextDueDate, out var parsedDue))
        {
            nextDue = parsedDue;
        }

        var billCurrency = FinanceMoney.ParseCurrency(request.Currency, FinanceCurrency.IRR);
        var normalizedBillAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount, billCurrency), billCurrency);

        var bill = new RecurringFinancialObligation
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            Category = string.IsNullOrWhiteSpace(request.Category) ? "utility" : request.Category.Trim(),
            Amount = normalizedBillAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            BranchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId,
            FinanceAccountId = accId,
            Cycle = billDto.Cycle,
            NextDueDate = nextDue,
            AutoPay = request.AutoPay,
            VendorName = request.Vendor ?? request.VendorName,
            IsActive = request.IsActive,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        await _unitOfWork.Finance.AddBillAsync(bill, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new RecurringBillDto
        {
            Id = bill.Id,
            TenantId = bill.TenantId,
            Name = bill.Name,
            Category = bill.Category,
            Amount = bill.Amount,
            Currency = bill.Currency,
            BranchId = bill.BranchId,
            FinanceAccountId = bill.FinanceAccountId,
            Cycle = bill.Cycle,
            NextDueDate = bill.NextDueDate,
            AutoPay = bill.AutoPay,
            VendorName = bill.VendorName,
            IsActive = bill.IsActive
        };
    }

    public async Task<RecurringBillDto?> UpdateBillAsync(string id, UpdateRecurringBillDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var bill = await _unitOfWork.Finance.GetBillForUpdateAsync(id, tenantId, cancellationToken);
        if (bill is null) return null;

        if (!string.IsNullOrWhiteSpace(request.Name)) bill.Name = request.Name.Trim();
        if (!string.IsNullOrWhiteSpace(request.Category)) bill.Category = request.Category.Trim();
        if (request.Amount.HasValue && request.Amount.Value > 0)
        {
            var currency = !string.IsNullOrWhiteSpace(request.Currency)
                ? FinanceMoney.ParseCurrency(request.Currency, bill.Currency)
                : bill.Currency;
            bill.Amount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount.Value, currency), currency);
            bill.Currency = FinanceMoney.CanonicalCurrency;
        }
        if (!string.IsNullOrWhiteSpace(request.AccountId)) bill.FinanceAccountId = request.AccountId;
        if (request.BranchId != null) bill.BranchId = request.BranchId == "all" ? null : request.BranchId;
        if (request.AutoPay.HasValue) bill.AutoPay = request.AutoPay.Value;
        if (request.IsActive.HasValue) bill.IsActive = request.IsActive.Value;
        if (!string.IsNullOrWhiteSpace(request.Vendor)) bill.VendorName = request.Vendor;
        if (!string.IsNullOrWhiteSpace(request.NextDueDate) && DateTime.TryParse(request.NextDueDate, out var parsedDue))
        {
            bill.NextDueDate = parsedDue;
        }
        if (!string.IsNullOrWhiteSpace(request.Cycle))
        {
            bill.Cycle = request.Cycle.ToLowerInvariant() switch
            {
                "weekly" => RecurrenceCycle.Weekly,
                "monthly" => RecurrenceCycle.Monthly,
                "quarterly" => RecurrenceCycle.Quarterly,
                "yearly" => RecurrenceCycle.Yearly,
                _ => bill.Cycle
            };
        }

        bill.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        return new RecurringBillDto
        {
            Id = bill.Id,
            TenantId = bill.TenantId,
            Name = bill.Name,
            Category = bill.Category,
            Amount = bill.Amount,
            Currency = bill.Currency,
            BranchId = bill.BranchId,
            FinanceAccountId = bill.FinanceAccountId,
            Cycle = bill.Cycle,
            NextDueDate = bill.NextDueDate,
            AutoPay = bill.AutoPay,
            VendorName = bill.VendorName,
            IsActive = bill.IsActive
        };
    }

    public async Task<RecurringBillDto?> ToggleBillAutoPayAsync(string id, bool autoPay, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var bill = await _unitOfWork.Finance.GetBillForUpdateAsync(id, tenantId, cancellationToken);
        if (bill is null) return null;

        bill.AutoPay = autoPay;
        bill.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        return new RecurringBillDto
        {
            Id = bill.Id,
            TenantId = bill.TenantId,
            Name = bill.Name,
            Category = bill.Category,
            Amount = bill.Amount,
            Currency = bill.Currency,
            BranchId = bill.BranchId,
            FinanceAccountId = bill.FinanceAccountId,
            Cycle = bill.Cycle,
            NextDueDate = bill.NextDueDate,
            AutoPay = bill.AutoPay,
            VendorName = bill.VendorName,
            IsActive = bill.IsActive
        };
    }

    public async Task<PayBillResultDto> PayBillAsync(string id, PayBillDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        await EnsureDefaultsForTenantAsync(normalizedTenantId, cancellationToken);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var bill = await _unitOfWork.Finance.GetBillForUpdateAsync(id, normalizedTenantId, ct);
            if (bill is null) throw new KeyNotFoundException($"Bill '{id}' was not found.");

            var accountId = string.IsNullOrWhiteSpace(request.AccountId) ? bill.FinanceAccountId : request.AccountId;
            var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(accountId, normalizedTenantId, ct);
            if (account is null) throw new KeyNotFoundException($"Finance account '{accountId}' was not found.");

            var paymentDate = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(request.PaymentDate) && DateTime.TryParse(request.PaymentDate, out var pd))
            {
                paymentDate = pd;
            }

            await EnsureAccountingPeriodOpenAsync(normalizedTenantId, paymentDate, ct);

            var now = DateTime.UtcNow;
            var tx = new FinancialTransaction
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = normalizedTenantId,
                Code = await NextTransactionCodeAsync(normalizedTenantId, ct),
                Status = FinancialTransactionStatus.Completed,
                SourceDocumentType = FinanceSourceDocumentType.RecurringBill,
                SourceDocumentId = bill.Id,
                Direction = FinanceTransactionDirection.Credit,
                Amount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(bill.Amount, bill.Currency), bill.Currency),
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentMethod = FinancePaymentMethod.BankTransfer,
                FinanceAccountId = account.Id,
                BranchId = bill.BranchId ?? account.BranchId,
                Category = bill.Category,
                CounterpartyName = bill.VendorName,
                Description = !string.IsNullOrWhiteSpace(request.Note) ? request.Note : $"Payment for {bill.Name}",
                TransactionDate = paymentDate,
                IsAutomated = false,
                CreatedTime = now,
                ModifiedTime = now
            };
            await _unitOfWork.Finance.AddTransactionAsync(tx, ct);

            await PostTransactionAsync(tx, null, ct);

            bill.NextDueDate = bill.Cycle switch
            {
                RecurrenceCycle.Weekly => bill.NextDueDate.AddDays(7),
                RecurrenceCycle.Monthly => bill.NextDueDate.AddMonths(1),
                RecurrenceCycle.Quarterly => bill.NextDueDate.AddMonths(3),
                RecurrenceCycle.Yearly => bill.NextDueDate.AddYears(1),
                _ => bill.NextDueDate.AddMonths(1)
            };
            bill.ModifiedTime = now;

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return new PayBillResultDto { Success = true, TransactionId = tx.Id };
        }, cancellationToken);
    }

    // Payroll
    public async Task<IReadOnlyList<PayrollLineDto>> GetPayrollAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var linesWithRuns = await _unitOfWork.Finance.PayrollLines
            .Join(_unitOfWork.Finance.PayrollRuns.Where(r => r.TenantId == tenantId && !r.IsDeleted), line => line.PayrollRunId, run => run.Id, (line, run) => new { line, run })
            .Where(x => !x.line.IsDeleted)
            .OrderByDescending(x => x.run.CreatedTime)
            .ThenBy(x => x.line.EmployeeName)
            .ToListAsync(cancellationToken);

        var lineIds = linesWithRuns.Select(x => x.line.Id).ToList();
        var txs = await _unitOfWork.Finance.FinancialTransactions
            .Where(t => t.TenantId == tenantId && t.SourceDocumentType == FinanceSourceDocumentType.Payroll && t.SourceDocumentId != null && lineIds.Contains(t.SourceDocumentId) && t.Status == FinancialTransactionStatus.Completed && !t.IsDeleted)
            .ToDictionaryAsync(t => t.SourceDocumentId!, cancellationToken);

        return linesWithRuns.Select(x =>
        {
            txs.TryGetValue(x.line.Id, out var tx);
            var isPaid = tx != null || x.run.Status == PayrollRunStatus.Paid;
            var status = isPaid ? PayrollRunStatus.Paid : x.run.Status;
            var paymentDate = tx?.TransactionDate ?? x.run.PaidOn;

            return new PayrollLineDto
            {
                Id = x.line.Id,
                PayrollRunId = x.line.PayrollRunId,
                EmployeeId = x.line.EmployeeId,
                EmployeeName = x.line.EmployeeName,
                Position = x.line.Position,
                BranchId = x.line.BranchId,
                BaseSalary = x.line.BaseSalary,
                Bonus = x.line.Bonus,
                Deductions = x.line.Deductions,
                TaxWithheld = x.line.TaxWithheld,
                InsuranceWithheld = x.line.InsuranceWithheld,
                NetPay = x.line.NetPay,
                Status = status,
                Period = x.run.PeriodCode,
                PaymentDate = paymentDate != null ? paymentDate.Value.ToString("o") : null
            };
        }).ToList();
    }

    public async Task<PayrollLineDto> CreatePayrollEntryAsync(CreatePayrollEntryDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.EmployeeName)) throw new ArgumentException("Employee name is required.");
        if (request.BaseSalary <= 0) throw new ArgumentException("Base salary must be positive.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        var period = string.IsNullOrWhiteSpace(request.Period) ? DateTime.UtcNow.ToString("yyyy-MM") : request.Period.Trim();

        var run = await _unitOfWork.Finance.PayrollRuns
            .AsTracking()
            .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.PeriodCode == period && r.BranchId == request.BranchId && !r.IsDeleted, cancellationToken);

        if (run is null)
        {
            run = new PayrollRun
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                PeriodCode = period,
                BranchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId,
                Status = PayrollRunStatus.Draft,
                Currency = FinanceCurrency.IRR,
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow
            };
            await _unitOfWork.Finance.AddPayrollRunAsync(run, cancellationToken);
        }

        var inputCurrency = FinanceMoney.ParseCurrency(request.Currency, FinanceCurrency.IRR);
        var normalizedBaseSalary = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.BaseSalary, inputCurrency), inputCurrency);
        var bonus = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Bonus ?? 0m, inputCurrency), inputCurrency);
        var deductions = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Deductions ?? 0m, inputCurrency), inputCurrency);
        var netPay = request.NetPay.HasValue
            ? FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.NetPay.Value, inputCurrency), inputCurrency)
            : Math.Max(0m, normalizedBaseSalary + bonus - deductions);

        var line = new PayrollLine
        {
            Id = Guid.NewGuid().ToString(),
            PayrollRunId = run.Id,
            EmployeeId = string.IsNullOrWhiteSpace(request.EmployeeId) ? $"EMP-{Guid.NewGuid().ToString()[..6].ToUpper()}" : request.EmployeeId.Trim(),
            EmployeeName = request.EmployeeName.Trim(),
            Position = request.Position?.Trim(),
            BranchId = run.BranchId,
            BaseSalary = normalizedBaseSalary,
            Bonus = bonus,
            Deductions = deductions,
            NetPay = netPay,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        await _unitOfWork.Finance.AddPayrollLineAsync(line, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new PayrollLineDto
        {
            Id = line.Id,
            PayrollRunId = run.Id,
            EmployeeId = line.EmployeeId,
            EmployeeName = line.EmployeeName,
            Position = line.Position,
            BranchId = line.BranchId,
            BaseSalary = line.BaseSalary,
            Bonus = line.Bonus,
            Deductions = line.Deductions,
            NetPay = line.NetPay,
            Status = run.Status,
            Period = run.PeriodCode
        };
    }

    public async Task<PayBillResultDto> PayPayrollEntryAsync(string id, PayPayrollEntryDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        await EnsureDefaultsForTenantAsync(normalizedTenantId, cancellationToken);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var line = await _unitOfWork.Finance.GetPayrollLineForUpdateAsync(id, ct);
            if (line is null) throw new KeyNotFoundException($"Payroll entry '{id}' was not found.");

            var run = await _unitOfWork.Finance.GetPayrollRunForUpdateAsync(line.PayrollRunId, normalizedTenantId, ct);
            if (run is null) throw new KeyNotFoundException($"Payroll run for '{id}' was not found.");

            var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.AccountId, normalizedTenantId, ct);
            if (account is null) throw new KeyNotFoundException($"Finance account '{request.AccountId}' was not found.");

            var alreadyPaid = await _unitOfWork.Finance.FinancialTransactions.AnyAsync(
                t => t.TenantId == normalizedTenantId
                     && t.SourceDocumentType == FinanceSourceDocumentType.Payroll
                     && t.SourceDocumentId == line.Id
                     && t.Status == FinancialTransactionStatus.Completed
                     && !t.IsDeleted,
                ct);
            if (alreadyPaid)
            {
                throw new InvalidOperationException($"Payroll entry '{line.Id}' has already been paid.");
            }

            var paymentDate = DateTime.UtcNow;
            await EnsureAccountingPeriodOpenAsync(normalizedTenantId, paymentDate, ct);

            var tx = new FinancialTransaction
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = normalizedTenantId,
                Code = await NextTransactionCodeAsync(normalizedTenantId, ct),
                Status = FinancialTransactionStatus.Completed,
                SourceDocumentType = FinanceSourceDocumentType.Payroll,
                SourceDocumentId = line.Id,
                IdempotencyKey = $"payroll:{line.Id}",
                Direction = FinanceTransactionDirection.Credit,
                Amount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(line.NetPay, run.Currency), run.Currency),
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentMethod = FinancePaymentMethod.BankTransfer,
                FinanceAccountId = account.Id,
                BranchId = line.BranchId ?? account.BranchId,
                Category = "Salary",
                CounterpartyName = line.EmployeeName,
                Description = !string.IsNullOrWhiteSpace(request.Note) ? request.Note : $"Payroll payment to {line.EmployeeName}",
                TransactionDate = paymentDate,
                IsAutomated = false,
                CreatedTime = paymentDate,
                ModifiedTime = paymentDate
            };
            await _unitOfWork.Finance.AddTransactionAsync(tx, ct);

            await PostTransactionAsync(tx, null, ct);

            var remainingUnpaidLines = await _unitOfWork.Finance.PayrollLines
                .Where(l => l.PayrollRunId == run.Id && l.Id != line.Id && !l.IsDeleted &&
                            !_unitOfWork.Finance.FinancialTransactions.Any(t => t.TenantId == normalizedTenantId && t.SourceDocumentType == FinanceSourceDocumentType.Payroll && t.SourceDocumentId == l.Id && t.Status == FinancialTransactionStatus.Completed && !t.IsDeleted))
                .AnyAsync(ct);

            if (!remainingUnpaidLines)
            {
                run.Status = PayrollRunStatus.Paid;
                run.PaidOn = paymentDate;
                run.ModifiedTime = paymentDate;
            }

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return new PayBillResultDto { Success = true, TransactionId = tx.Id };
        }, cancellationToken);
    }

    public async Task<RunPayrollCycleResultDto> RunPayrollCycleAsync(RunPayrollCycleDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId)) throw new ArgumentException("Payment account is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var paymentDate = DateTime.UtcNow;
            await EnsureAccountingPeriodOpenAsync(tenantId, paymentDate, ct);

            var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.AccountId, tenantId, ct);
            if (account is null) throw new KeyNotFoundException($"Finance account '{request.AccountId}' was not found.");

            var branchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId;

            var runs = await _unitOfWork.Finance.PayrollRuns
                .AsTracking()
                .Where(r => r.TenantId == tenantId && r.PeriodCode == request.Period && (branchId == null || r.BranchId == branchId) && !r.IsDeleted)
                .ToListAsync(ct);

            var alreadyPaidLineIds = (await _unitOfWork.Finance.FinancialTransactions
                .Where(t => t.TenantId == tenantId && t.SourceDocumentType == FinanceSourceDocumentType.Payroll && t.SourceDocumentId != null && t.Status == FinancialTransactionStatus.Completed && !t.IsDeleted)
                .Select(t => t.SourceDocumentId!)
                .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);

            int processed = 0;
            decimal totalAmount = 0m;

            foreach (var run in runs)
            {
                var lines = await _unitOfWork.Finance.PayrollLines
                    .Where(l => l.PayrollRunId == run.Id && !l.IsDeleted)
                    .ToListAsync(ct);

                var unpaidLines = lines.Where(l => !alreadyPaidLineIds.Contains(l.Id)).ToList();

                foreach (var line in unpaidLines)
                {
                    var amount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(line.NetPay, run.Currency), run.Currency);
                    var tx = new FinancialTransaction
                    {
                        Id = Guid.NewGuid().ToString(),
                        TenantId = tenantId,
                        Code = await NextTransactionCodeAsync(tenantId, ct),
                        Status = FinancialTransactionStatus.Completed,
                        SourceDocumentType = FinanceSourceDocumentType.Payroll,
                        SourceDocumentId = line.Id,
                        IdempotencyKey = $"payroll:{line.Id}",
                        Direction = FinanceTransactionDirection.Credit,
                        Amount = amount,
                        Currency = FinanceMoney.CanonicalCurrency,
                        PaymentMethod = FinancePaymentMethod.BankTransfer,
                        FinanceAccountId = account.Id,
                        BranchId = line.BranchId ?? account.BranchId,
                        Category = "Salary",
                        CounterpartyName = line.EmployeeName,
                        Description = $"Payroll cycle {request.Period} payment to {line.EmployeeName}",
                        TransactionDate = paymentDate,
                        IsAutomated = true,
                        CreatedTime = paymentDate,
                        ModifiedTime = paymentDate
                    };
                    await _unitOfWork.Finance.AddTransactionAsync(tx, ct);
                    await PostTransactionAsync(tx, null, ct);
                    alreadyPaidLineIds.Add(line.Id);

                    processed++;
                    totalAmount += amount;
                }

                run.Status = PayrollRunStatus.Paid;
                run.PaidOn = paymentDate;
                run.ModifiedTime = paymentDate;
            }

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            return new RunPayrollCycleResultDto
            {
                Success = true,
                ProcessedCount = processed,
                TotalAmount = totalAmount
            };
        }, cancellationToken);
    }

    // Overview & Reports
    public async Task<FinanceOverviewDto> GetOverviewAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var tx = FilterCompletedTransactions(tenantId, from, to);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            tx = tx.Where(x => x.BranchId == branchId);
        }

        var grossIncome = await tx
            .Where(x => x.Direction == FinanceTransactionDirection.Debit && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund)
            .SumAsync(x => x.Amount, cancellationToken);
        var refunds = await tx
            .Where(x => x.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund && x.Direction == FinanceTransactionDirection.Credit)
            .SumAsync(x => x.Amount, cancellationToken);
        var expense = await tx
            .Where(x => x.Direction == FinanceTransactionDirection.Credit && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund)
            .SumAsync(x => x.Amount, cancellationToken);

        var pending = _unitOfWork.Finance.FinancialTransactions.Where(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.PendingApproval && !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            pending = pending.Where(x => x.BranchId == branchId);
        }

        var accountsQuery = _unitOfWork.Finance.FinanceAccounts.Where(x => x.TenantId == tenantId && x.IsActive && !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            accountsQuery = accountsQuery.Where(x => x.BranchId == branchId);
        }

        var accountBalances = await accountsQuery
            .Select(x => new { x.CurrentBalance, x.Currency })
            .ToListAsync(cancellationToken);
        var cashOnHand = accountBalances.Sum(a =>
            a.Currency is FinanceCurrency.IRR or FinanceCurrency.IRT
                ? FinanceMoney.ToCanonical(a.CurrentBalance, a.Currency)
                : 0m);

        var scheduledQuery = _unitOfWork.Finance.FinancialTransactions
            .Where(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.Scheduled && !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            scheduledQuery = scheduledQuery.Where(x => x.BranchId == branchId);
        }

        return new FinanceOverviewDto
        {
            TotalIncome = grossIncome - refunds,
            TotalExpense = expense,
            CashOnHand = cashOnHand,
            PendingApprovals = await pending.CountAsync(cancellationToken),
            PendingApprovalAmount = await pending.SumAsync(x => x.Amount, cancellationToken),
            ScheduledPayments = await scheduledQuery.CountAsync(cancellationToken),
            BranchCount = await _unitOfWork.Finance.FinanceBranches.CountAsync(x => x.TenantId == tenantId && x.IsActive && !x.IsDeleted, cancellationToken),
            Currency = FinanceMoney.CanonicalCurrency
        };
    }

    public async Task<IReadOnlyList<CashFlowPointDto>> GetCashFlowAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, int days = 14, CancellationToken cancellationToken = default)
    {
        days = Math.Clamp(days, 1, 90);
        var startDate = from ?? DateTime.UtcNow.Date.AddDays(-(days - 1));
        var endDate = to ?? DateTime.UtcNow.Date;

        var q = _unitOfWork.Finance.FinancialTransactions
            .Where(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.Completed && x.TransactionDate >= startDate && x.TransactionDate <= endDate.AddDays(1) && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            q = q.Where(x => x.BranchId == branchId);
        }

        var grouped = await q
            .GroupBy(x => x.TransactionDate.Date)
            .Select(g => new
            {
                Date = g.Key,
                Income = g.Where(x => x.Direction == FinanceTransactionDirection.Debit).Sum(x => x.Amount),
                Expense = g.Where(x => x.Direction == FinanceTransactionDirection.Credit).Sum(x => x.Amount)
            })
            .ToListAsync(cancellationToken);

        var totalDays = Math.Max(1, (int)(endDate - startDate).TotalDays + 1);
        if (totalDays > 90) totalDays = 90;

        return Enumerable.Range(0, totalDays)
            .Select(offset => DateOnly.FromDateTime(startDate.AddDays(offset)))
            .Select(day =>
            {
                var row = grouped.FirstOrDefault(x => DateOnly.FromDateTime(x.Date) == day);
                return new CashFlowPointDto(day, row?.Income ?? 0m, row?.Expense ?? 0m);
            })
            .ToList();
    }

    public async Task<IReadOnlyList<BranchPerformanceDto>> GetBranchPerformanceAsync(string tenantId = FinanceDefaults.TenantId, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var branches = await _unitOfWork.Finance.FinanceBranches.Where(x => x.TenantId == tenantId && !x.IsDeleted).ToListAsync(cancellationToken);
        var grouped = await FilterCompletedTransactions(tenantId, from, to)
            .GroupBy(x => x.BranchId)
            .Select(g => new
            {
                BranchId = g.Key,
                GrossIncome = g.Where(x => x.Direction == FinanceTransactionDirection.Debit && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund).Sum(x => x.Amount),
                Refunds = g.Where(x => x.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund && x.Direction == FinanceTransactionDirection.Credit).Sum(x => x.Amount),
                Expense = g.Where(x => x.Direction == FinanceTransactionDirection.Credit && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund).Sum(x => x.Amount)
            })
            .ToListAsync(cancellationToken);

        return branches.Select(branch =>
        {
            var row = grouped.FirstOrDefault(x => x.BranchId == branch.Id);
            return new BranchPerformanceDto
            {
                BranchId = branch.Id,
                BranchName = branch.Name,
                Income = (row?.GrossIncome ?? 0m) - (row?.Refunds ?? 0m),
                Expense = row?.Expense ?? 0m
            };
        }).ToList();
    }

    // Orders Integration
    public async Task<FinancialTransactionDto> RecordOrderPaymentAsync(RecordOrderFinanceDto request, CancellationToken cancellationToken = default)
    {
        var results = await RecordOrderPaymentsAsync(new[] { request }, cancellationToken);
        return results.Single();
    }

    public async Task<IReadOnlyList<FinancialTransactionDto>> RecordOrderPaymentsAsync(IEnumerable<RecordOrderFinanceDto> requests, CancellationToken cancellationToken = default)
    {
        var requestList = requests?.ToList() ?? new List<RecordOrderFinanceDto>();
        if (requestList.Count == 0) return Array.Empty<FinancialTransactionDto>();

        var tenantIds = requestList
            .Select(r => string.IsNullOrWhiteSpace(r.TenantId) ? FinanceDefaults.TenantId : r.TenantId.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var tenantId in tenantIds)
        {
            await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var results = new List<FinancialTransactionDto>(requestList.Count);
            var ordersDict = new Dictionary<string, Order>(StringComparer.Ordinal);
            var existingPaidByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var batchPaidByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var seenIdempotencyKeys = new Dictionary<(string TenantId, string Key), FinancialTransactionDto>();
            var seenPaymentKeys = new Dictionary<(string TenantId, string OrderId, string PaymentId), FinancialTransactionDto>();
            var createdAny = false;

            foreach (var orderId in requestList.Select(r => r.OrderId).Distinct(StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException("Order id is required.");
                var order = await _unitOfWork.Orders.GetOrderWithItemsAsync(orderId)
                    ?? throw new KeyNotFoundException($"Order {orderId} was not found.");
                if (order.IsDeleted) throw new KeyNotFoundException($"Order {orderId} was not found.");
                ordersDict[orderId] = order;
            }

            foreach (var request in requestList)
            {
                var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
                var order = ordersDict[request.OrderId];
                var paymentId = NormalizeOptional(request.PaymentId);
                var idempotencyKey = NormalizeOptional(request.IdempotencyKey);

                if (idempotencyKey is not null && seenIdempotencyKeys.TryGetValue((tenantId, idempotencyKey), out var batchDupByKey))
                {
                    results.Add(batchDupByKey);
                    continue;
                }
                if (paymentId is not null && seenPaymentKeys.TryGetValue((tenantId, order.Id, paymentId), out var batchDupByPayment))
                {
                    results.Add(batchDupByPayment);
                    continue;
                }

                var existing = await FindExistingTransactionByIdempotencyAsync(
                    tenantId,
                    idempotencyKey,
                    FinanceSourceDocumentType.SalesOrder,
                    order.Id,
                    paymentId,
                    ct);
                if (existing is not null)
                {
                    var existingDto = ToTransactionDto(existing);
                    if (idempotencyKey is not null) seenIdempotencyKeys[(tenantId, idempotencyKey)] = existingDto;
                    if (paymentId is not null) seenPaymentKeys[(tenantId, order.Id, paymentId)] = existingDto;
                    results.Add(existingDto);
                    continue;
                }

                var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
                if (normalizedAmount <= 0m)
                {
                    throw new ArgumentException($"Payment amount for order '{order.Id}' must be greater than zero.");
                }
                var canonicalAmount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);

                var orderFinalAmount = FinanceMoney.Normalize(order.FinalAmount, FinanceMoney.CanonicalCurrency);
                if (orderFinalAmount <= 0m)
                {
                    throw new InvalidOperationException("Cannot post a zero or negative order total.");
                }

                var orderKey = (tenantId, order.Id);
                if (!existingPaidByKey.TryGetValue(orderKey, out var existingPaid))
                {
                    existingPaid = await _unitOfWork.Finance.FinancialTransactions
                        .Where(x => x.TenantId == tenantId
                                    && x.SourceDocumentType == FinanceSourceDocumentType.SalesOrder
                                    && x.SourceDocumentId == order.Id
                                    && x.Status == FinancialTransactionStatus.Completed
                                    && !x.IsDeleted)
                        .SumAsync(x => x.Amount, ct);
                    existingPaidByKey[orderKey] = existingPaid;
                }

                var newTotalForOrder = batchPaidByKey.GetValueOrDefault(orderKey) + canonicalAmount;
                if (existingPaid + newTotalForOrder > orderFinalAmount)
                {
                    throw new InvalidOperationException(
                        $"Total completed payments ({existingPaid + newTotalForOrder}) for order '{order.Id}' would exceed order final amount ({orderFinalAmount}).");
                }

                batchPaidByKey[orderKey] = newTotalForOrder;

                var createDto = new CreateFinancialTransactionDto
                {
                    TenantId = tenantId,
                    SourceDocumentType = FinanceSourceDocumentType.SalesOrder,
                    SourceDocumentId = order.Id,
                    PaymentId = paymentId,
                    IdempotencyKey = idempotencyKey,
                    Direction = FinanceTransactionDirection.Debit,
                    Amount = canonicalAmount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    PaymentMethod = request.PaymentMethod,
                    FinanceAccountId = request.FinanceAccountId,
                    BranchId = request.BranchId,
                    Category = "Sales",
                    CounterpartyId = request.CounterpartyId ?? order.CustomerId,
                    CounterpartyName = request.CounterpartyName,
                    Description = $"Sales order {order.Id}",
                    TransactionDate = order.PaymentDate ?? DateTime.UtcNow,
                    AutoPost = true
                };

                var tx = await BuildAndPostTransactionAsync(createDto, ct);
                var dto = ToTransactionDto(tx);
                if (idempotencyKey is not null) seenIdempotencyKeys[(tenantId, idempotencyKey)] = dto;
                if (paymentId is not null) seenPaymentKeys[(tenantId, order.Id, paymentId)] = dto;
                results.Add(dto);
                createdAny = true;
            }

            if (createdAny)
            {
                await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            }

            return results;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FinancialTransactionDto>> RecordOrderRefundsAsync(IEnumerable<RecordOrderRefundDto> requests, CancellationToken cancellationToken = default)
    {
        var requestList = requests?.ToList() ?? new List<RecordOrderRefundDto>();
        if (requestList.Count == 0) return Array.Empty<FinancialTransactionDto>();

        var tenantIds = requestList
            .Select(r => string.IsNullOrWhiteSpace(r.TenantId) ? FinanceDefaults.TenantId : r.TenantId.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var tenantId in tenantIds)
        {
            await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var results = new List<FinancialTransactionDto>(requestList.Count);
            var ordersDict = new Dictionary<string, Order>(StringComparer.Ordinal);
            var existingRefundedByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var batchRefundedByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var seenIdempotencyKeys = new Dictionary<(string TenantId, string Key), FinancialTransactionDto>();
            var seenPaymentKeys = new Dictionary<(string TenantId, string OrderId, string PaymentId), FinancialTransactionDto>();
            var createdAny = false;

            foreach (var orderId in requestList.Select(r => r.OrderId).Distinct(StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException("Order id is required.");
                var order = await _unitOfWork.Orders.GetOrderWithItemsAsync(orderId)
                    ?? throw new KeyNotFoundException($"Order {orderId} was not found.");
                if (order.IsDeleted) throw new KeyNotFoundException($"Order {orderId} was not found.");
                ordersDict[orderId] = order;
            }

            foreach (var request in requestList)
            {
                var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
                var order = ordersDict[request.OrderId];
                var paymentId = NormalizeOptional(request.PaymentId);
                var idempotencyKey = NormalizeOptional(request.IdempotencyKey);

                if (idempotencyKey is not null && seenIdempotencyKeys.TryGetValue((tenantId, idempotencyKey), out var batchDupByKey))
                {
                    results.Add(batchDupByKey);
                    continue;
                }
                if (paymentId is not null && seenPaymentKeys.TryGetValue((tenantId, order.Id, paymentId), out var batchDupByPayment))
                {
                    results.Add(batchDupByPayment);
                    continue;
                }

                var existing = await FindExistingTransactionByIdempotencyAsync(
                    tenantId,
                    idempotencyKey,
                    FinanceSourceDocumentType.CustomerRefund,
                    order.Id,
                    paymentId,
                    ct);
                if (existing is not null)
                {
                    var existingDto = ToTransactionDto(existing);
                    if (idempotencyKey is not null) seenIdempotencyKeys[(tenantId, idempotencyKey)] = existingDto;
                    if (paymentId is not null) seenPaymentKeys[(tenantId, order.Id, paymentId)] = existingDto;
                    results.Add(existingDto);
                    continue;
                }

                var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
                if (normalizedAmount <= 0m)
                {
                    throw new ArgumentException($"Refund amount for order '{order.Id}' must be greater than zero.");
                }
                var canonicalAmount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);

                var orderFinalAmount = FinanceMoney.Normalize(order.FinalAmount, FinanceMoney.CanonicalCurrency);
                if (orderFinalAmount <= 0m)
                {
                    throw new InvalidOperationException("Cannot refund a zero or negative order total.");
                }

                var orderKey = (tenantId, order.Id);
                if (!existingRefundedByKey.TryGetValue(orderKey, out var existingRefunded))
                {
                    existingRefunded = await _unitOfWork.Finance.FinancialTransactions
                        .Where(x => x.TenantId == tenantId
                                    && x.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund
                                    && x.SourceDocumentId == order.Id
                                    && x.Status == FinancialTransactionStatus.Completed
                                    && !x.IsDeleted)
                        .SumAsync(x => x.Amount, ct);
                    existingRefundedByKey[orderKey] = existingRefunded;
                }

                var newRefundTotalForOrder = batchRefundedByKey.GetValueOrDefault(orderKey) + canonicalAmount;
                if (existingRefunded + newRefundTotalForOrder > orderFinalAmount)
                {
                    throw new InvalidOperationException(
                        $"Total refunds ({existingRefunded + newRefundTotalForOrder}) for order '{order.Id}' would exceed order final amount ({orderFinalAmount}).");
                }

                batchRefundedByKey[orderKey] = newRefundTotalForOrder;

                var createDto = new CreateFinancialTransactionDto
                {
                    TenantId = tenantId,
                    SourceDocumentType = FinanceSourceDocumentType.CustomerRefund,
                    SourceDocumentId = order.Id,
                    PaymentId = paymentId,
                    IdempotencyKey = idempotencyKey,
                    Direction = FinanceTransactionDirection.Credit,
                    Amount = canonicalAmount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    PaymentMethod = request.PaymentMethod,
                    FinanceAccountId = request.FinanceAccountId,
                    BranchId = request.BranchId,
                    Category = "Sales Returns & Allowances",
                    CounterpartyId = request.CounterpartyId ?? order.CustomerId,
                    CounterpartyName = request.CounterpartyName,
                    Description = string.IsNullOrWhiteSpace(request.Description) ? $"Customer refund for order {order.Id}" : request.Description.Trim(),
                    TransactionDate = request.RefundDate ?? DateTime.UtcNow,
                    AutoPost = true
                };

                var tx = await BuildAndPostTransactionAsync(createDto, ct);
                var dto = ToTransactionDto(tx);
                if (idempotencyKey is not null) seenIdempotencyKeys[(tenantId, idempotencyKey)] = dto;
                if (paymentId is not null) seenPaymentKeys[(tenantId, order.Id, paymentId)] = dto;
                results.Add(dto);
                createdAny = true;
            }

            if (createdAny)
            {
                await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            }

            return results;
        }, cancellationToken);
    }

    public Task<JournalEntryDto?> RecordInventoryCogsAsync(RecordInventoryCogsDto request, CancellationToken cancellationToken = default) =>
        RecordInventoryCogsInternalAsync(request, isReversal: false, cancellationToken);

    public Task<JournalEntryDto?> RecordInventoryCogsReversalAsync(RecordInventoryCogsDto request, CancellationToken cancellationToken = default) =>
        RecordInventoryCogsInternalAsync(request, isReversal: true, cancellationToken);

    private async Task<JournalEntryDto?> RecordInventoryCogsInternalAsync(
        RecordInventoryCogsDto request,
        bool isReversal,
        CancellationToken cancellationToken)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
        var canonicalAmount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);
        if (canonicalAmount <= 0m) return null;

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == tenantId && (a.Code == InventoryAccountCode || a.Code == CogsAccountCode) && !a.IsDeleted)
            .ToDictionaryAsync(a => a.Code, StringComparer.Ordinal, cancellationToken);

        if (!accounts.TryGetValue(InventoryAccountCode, out var inventoryAccount))
        {
            throw new InvalidOperationException($"Chart of account '{InventoryAccountCode}' (Inventory) was not found for tenant '{tenantId}'.");
        }
        if (!accounts.TryGetValue(CogsAccountCode, out var cogsAccount))
        {
            throw new InvalidOperationException($"Chart of account '{CogsAccountCode}' (Cost of Goods Sold) was not found for tenant '{tenantId}'.");
        }

        var description = !string.IsNullOrWhiteSpace(request.Description)
            ? request.Description.Trim()
            : isReversal
                ? $"Inventory/COGS reversal for order {request.OrderId}"
                : $"Cost of goods sold for order {request.OrderId}";

        var journalDto = new CreateJournalEntryDto
        {
            TenantId = tenantId,
            BranchId = request.BranchId,
            Date = (request.AccountingDate ?? DateTime.UtcNow).ToString("o"),
            Description = description,
            Currency = FinanceMoney.CanonicalCurrency,
            Lines = isReversal
                ? new List<CreateJournalEntryLineDto>
                {
                    new() { AccountId = inventoryAccount.Id, Debit = canonicalAmount, Credit = 0m, Description = "Inventory restored" },
                    new() { AccountId = cogsAccount.Id, Debit = 0m, Credit = canonicalAmount, Description = "COGS reversed" }
                }
                : new List<CreateJournalEntryLineDto>
                {
                    new() { AccountId = cogsAccount.Id, Debit = canonicalAmount, Credit = 0m, Description = "COGS recognized" },
                    new() { AccountId = inventoryAccount.Id, Debit = 0m, Credit = canonicalAmount, Description = "Inventory issued" }
                }
        };

        return await CreateJournalEntryCoreAsync(
            journalDto,
            FinanceSourceDocumentType.InventoryAdjustment,
            NormalizeOptional(request.OrderId),
            explicitUserId: null,
            cancellationToken);
    }

    private IQueryable<FinancialTransaction> FilterCompletedTransactions(string tenantId, DateTime? from, DateTime? to)
    {
        return _unitOfWork.Finance.FinancialTransactions.Where(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.Completed && !x.IsDeleted && (from == null || x.TransactionDate >= from) && (to == null || x.TransactionDate <= to));
    }

    private async Task<FinancialTransaction> BuildAndPostTransactionAsync(CreateFinancialTransactionDto request, CancellationToken cancellationToken)
    {
        ValidateTransactionRequest(request);

        var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
        var canonicalAmount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);
        var status = request.AutoPost ? FinancialTransactionStatus.Completed : FinancialTransactionStatus.PendingApproval;

        DateTime txDate = request.TransactionDate ?? DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Date) && DateTime.TryParse(request.Date, out var parsedDate))
        {
            txDate = parsedDate;
        }

        var sourceDocType = request.SourceDocumentType;
        var direction = request.Direction;
        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            var normalizedType = request.Type.Trim().ToLowerInvariant();
            var dto = new FinancialTransactionDto { Type = normalizedType };
            sourceDocType = dto.SourceDocumentType;
            direction = normalizedType switch
            {
                "refund" or "purchase" or "salary" or "bill" or "tax" or "expense" => FinanceTransactionDirection.Credit,
                "sale" or "income_other" => FinanceTransactionDirection.Debit,
                _ => direction
            };
        }

        var paymentMethod = request.PaymentMethod;
        if (!string.IsNullOrWhiteSpace(request.Method))
        {
            var dto = new FinancialTransactionDto { Method = request.Method };
            paymentMethod = dto.PaymentMethod;
        }

        var now = DateTime.UtcNow;
        var tx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = request.TenantId,
            Code = await NextTransactionCodeAsync(request.TenantId, cancellationToken),
            Status = status,
            SourceDocumentType = sourceDocType,
            SourceDocumentId = NormalizeOptional(request.SourceDocumentId),
            PaymentId = NormalizeOptional(request.PaymentId),
            IdempotencyKey = NormalizeOptional(request.IdempotencyKey),
            Direction = direction,
            Amount = canonicalAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            PaymentMethod = paymentMethod,
            FinanceAccountId = request.FinanceAccountId,
            BranchId = request.BranchId,
            CostCenterId = request.CostCenterId,
            Category = request.Category,
            CounterpartyId = request.CounterpartyId,
            CounterpartyName = request.CounterpartyName,
            Description = request.Description,
            TransactionDate = txDate,
            IsAutomated = sourceDocType != FinanceSourceDocumentType.ManualJournal,
            CreatedTime = now,
            ModifiedTime = now
        };

        await _unitOfWork.Finance.AddTransactionAsync(tx, cancellationToken);

        if (request.AutoPost)
        {
            await PostTransactionAsync(tx, null, cancellationToken);
        }

        return tx;
    }

    private async Task PostTransactionAsync(FinancialTransaction tx, string? userId, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(tx.JournalEntryId)) return;

        await EnsureAccountingPeriodOpenAsync(tx.TenantId, tx.TransactionDate, cancellationToken);

        var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(tx.FinanceAccountId, tx.TenantId, cancellationToken)
            ?? throw new KeyNotFoundException($"Finance account {tx.FinanceAccountId} was not found.");

        var canonicalAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(tx.Amount, tx.Currency), tx.Currency);
        tx.Amount = canonicalAmount;
        tx.Currency = FinanceMoney.CanonicalCurrency;

        if (financeAccount.Currency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            throw new InvalidOperationException($"Finance account '{financeAccount.Name}' uses '{financeAccount.Currency}' which requires an explicit exchange rate to post against the canonical '{FinanceMoney.CanonicalCurrency}' ledger.");
        }

        if (string.IsNullOrWhiteSpace(tx.BranchId))
        {
            tx.BranchId = financeAccount.BranchId;
        }

        var cashLedgerAccount = await _unitOfWork.Finance.ChartOfAccounts
            .FirstOrDefaultAsync(x => x.TenantId == tx.TenantId && x.Id == financeAccount.LedgerAccountId && !x.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException($"Ledger account '{financeAccount.LedgerAccountId}' linked to finance account '{financeAccount.Name}' was not found.");
        if (!cashLedgerAccount.IsActive || !cashLedgerAccount.IsPostingAllowed)
        {
            throw new InvalidOperationException($"Ledger account '{cashLedgerAccount.Code} - {cashLedgerAccount.Name}' does not allow postings.");
        }

        var offsetAccount = await ResolveOffsetLedgerAccountAsync(tx, cancellationToken);
        if (!offsetAccount.IsActive || !offsetAccount.IsPostingAllowed)
        {
            throw new InvalidOperationException($"Offset ledger account '{offsetAccount.Code} - {offsetAccount.Name}' does not allow postings.");
        }

        var now = DateTime.UtcNow;
        var journal = new JournalEntry
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tx.TenantId,
            JournalNumber = await NextJournalNumberAsync(tx.TenantId, cancellationToken),
            AccountingDate = tx.TransactionDate,
            Status = JournalEntryStatus.Posted,
            SourceDocumentType = tx.SourceDocumentType,
            SourceDocumentId = tx.SourceDocumentId,
            BranchId = tx.BranchId,
            Description = tx.Description,
            PostedOn = now,
            PostedBy = ResolveCurrentUserId(userId),
            CreatedTime = now,
            ModifiedTime = now
        };

        var cashDebit = tx.Direction == FinanceTransactionDirection.Debit ? canonicalAmount : 0m;
        var cashCredit = tx.Direction == FinanceTransactionDirection.Credit ? canonicalAmount : 0m;
        var offsetDebit = tx.Direction == FinanceTransactionDirection.Credit ? canonicalAmount : 0m;
        var offsetCredit = tx.Direction == FinanceTransactionDirection.Debit ? canonicalAmount : 0m;

        journal.Lines.Add(CreateJournalLine(journal.Id, financeAccount.LedgerAccountId, tx, cashDebit, cashCredit, tx.Description));
        journal.Lines.Add(CreateJournalLine(journal.Id, offsetAccount.Id, tx, offsetDebit, offsetCredit, tx.Category));
        await _unitOfWork.Finance.AddJournalEntryAsync(journal, cancellationToken);

        var signedIrrDelta = tx.Direction == FinanceTransactionDirection.Debit ? canonicalAmount : -canonicalAmount;
        ApplyAccountBalanceDelta(financeAccount, signedIrrDelta, FinanceMoney.CanonicalCurrency);
        tx.JournalEntryId = journal.Id;
        tx.Status = FinancialTransactionStatus.Completed;
    }

    private async Task<JournalEntry?> ReverseJournalEntryCoreAsync(
        string journalEntryId,
        string reason,
        string actor,
        DateTime reversalDate,
        string? exactFinanceAccountId,
        CancellationToken cancellationToken)
    {
        var original = await _unitOfWork.Finance.GetJournalEntryForUpdateAsync(journalEntryId, cancellationToken);
        if (original is null) return null;

        if (original.Status == JournalEntryStatus.Reversed)
        {
            throw new InvalidOperationException($"Journal entry '{original.JournalNumber}' has already been reversed.");
        }
        if (original.Status != JournalEntryStatus.Posted)
        {
            throw new InvalidOperationException("Only posted journal entries can be reversed.");
        }

        var alreadyHasReversal = await _unitOfWork.Finance.JournalEntries.AnyAsync(
            j => j.TenantId == original.TenantId && j.ReversalOfJournalEntryId == original.Id && !j.IsDeleted,
            cancellationToken);
        if (alreadyHasReversal)
        {
            throw new InvalidOperationException($"Journal entry '{original.JournalNumber}' already has a reversal entry.");
        }

        await EnsureAccountingPeriodOpenAsync(original.TenantId, reversalDate, cancellationToken);

        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = original.TenantId,
            JournalNumber = await NextJournalNumberAsync(original.TenantId, cancellationToken),
            AccountingDate = reversalDate,
            Status = JournalEntryStatus.Posted,
            SourceDocumentType = original.SourceDocumentType,
            SourceDocumentId = original.SourceDocumentId,
            BranchId = original.BranchId,
            Description = $"Reversal of {original.JournalNumber}: {reason}",
            PostedOn = reversalDate,
            PostedBy = actor,
            ReversalOfJournalEntryId = original.Id,
            CreatedTime = reversalDate,
            ModifiedTime = reversalDate
        };

        var lineLedgerIds = original.Lines.Select(l => l.LedgerAccountId).Distinct(StringComparer.Ordinal).ToList();
        var chartAccounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == original.TenantId && lineLedgerIds.Contains(a.Id) && !a.IsDeleted)
            .ToDictionaryAsync(a => a.Id, StringComparer.Ordinal, cancellationToken);

        FinanceAccount? exactAccount = null;
        if (!string.IsNullOrWhiteSpace(exactFinanceAccountId))
        {
            exactAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(exactFinanceAccountId, original.TenantId, cancellationToken);
        }

        foreach (var line in original.Lines)
        {
            var revLine = new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = reversal.Id,
                LedgerAccountId = line.LedgerAccountId,
                CostCenterId = line.CostCenterId,
                BranchId = line.BranchId ?? original.BranchId,
                DebitAmount = line.CreditAmount,
                CreditAmount = line.DebitAmount,
                Currency = line.Currency,
                ExchangeRateToBase = line.ExchangeRateToBase,
                Description = $"Reversal: {line.Description}",
                CreatedTime = reversalDate,
                ModifiedTime = reversalDate
            };
            reversal.Lines.Add(revLine);

            var signedDelta = revLine.DebitAmount - revLine.CreditAmount;
            if (exactAccount is not null && string.Equals(exactAccount.LedgerAccountId, line.LedgerAccountId, StringComparison.Ordinal))
            {
                ApplyAccountBalanceDelta(exactAccount, signedDelta, revLine.Currency);
            }
            else if (chartAccounts.TryGetValue(line.LedgerAccountId, out var coa))
            {
                await ApplyFinanceAccountDeltaForLedgerLineAsync(
                    original.TenantId,
                    coa,
                    revLine.BranchId,
                    explicitFinanceAccountId: null,
                    signedDelta,
                    cancellationToken,
                    sourceCurrency: revLine.Currency);
            }
        }

        original.Status = JournalEntryStatus.Reversed;
        original.ModifiedTime = reversalDate;

        await _unitOfWork.Finance.AddJournalEntryAsync(reversal, cancellationToken);
        return reversal;
    }

    private async Task ApplyFinanceAccountDeltaForLedgerLineAsync(
        string tenantId,
        ChartOfAccount coa,
        string? branchId,
        string? explicitFinanceAccountId,
        decimal signedDelta,
        CancellationToken cancellationToken,
        FinanceCurrency sourceCurrency = FinanceCurrency.IRR)
    {
        if (!string.IsNullOrWhiteSpace(explicitFinanceAccountId))
        {
            var explicitAcc = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(explicitFinanceAccountId.Trim(), tenantId, cancellationToken)
                ?? throw new KeyNotFoundException($"Finance account '{explicitFinanceAccountId}' was not found.");
            if (!string.Equals(explicitAcc.LedgerAccountId, coa.Id, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Finance account '{explicitAcc.Name}' is not linked to ledger account '{coa.Code}'.");
            }
            if (!string.IsNullOrWhiteSpace(branchId) && !string.Equals(explicitAcc.BranchId, branchId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Finance account '{explicitAcc.Name}' does not belong to branch '{branchId}'.");
            }
            ApplyAccountBalanceDelta(explicitAcc, signedDelta, sourceCurrency);
            return;
        }

        var linkedAccounts = await _unitOfWork.Finance.FinanceAccounts
            .AsTracking()
            .Where(a => a.TenantId == tenantId && a.LedgerAccountId == coa.Id && !a.IsDeleted)
            .ToListAsync(cancellationToken);

        if (linkedAccounts.Count == 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(branchId))
        {
            throw new InvalidOperationException($"BranchId is required when posting to ledger account '{coa.Code} - {coa.Name}' because it is linked to a finance account.");
        }

        var branchMatches = linkedAccounts
            .Where(a => string.Equals(a.BranchId, branchId, StringComparison.Ordinal))
            .ToList();

        if (branchMatches.Count == 0)
        {
            return;
        }

        if (branchMatches.Count > 1)
        {
            throw new InvalidOperationException($"Multiple finance accounts are linked to ledger account '{coa.Code}' in branch '{branchId}'. Specify FinanceAccountId on the journal line.");
        }

        ApplyAccountBalanceDelta(branchMatches[0], signedDelta, sourceCurrency);
    }

    private static void ApplyAccountBalanceDelta(FinanceAccount account, decimal signedDelta, FinanceCurrency deltaCurrency)
    {
        var canonicalDelta = FinanceMoney.ToCanonical(signedDelta, deltaCurrency);
        var accountDelta = account.Currency switch
        {
            FinanceCurrency.IRR => canonicalDelta,
            FinanceCurrency.IRT => FinanceMoney.ToToman(canonicalDelta, FinanceCurrency.IRR),
            _ => throw new InvalidOperationException($"Finance account '{account.Name}' uses '{account.Currency}' which requires an explicit exchange rate.")
        };

        account.CurrentBalance = FinanceMoney.NormalizeSigned(account.CurrentBalance + accountDelta, account.Currency);
        account.ModifiedTime = DateTime.UtcNow;
    }

    private async Task EnsureAccountingPeriodOpenAsync(string tenantId, DateTime accountingDate, CancellationToken cancellationToken)
    {
        var blockingPeriod = await _unitOfWork.Finance.AccountingPeriods
            .Where(p => p.TenantId == tenantId
                        && !p.IsDeleted
                        && p.StartsOn <= accountingDate
                        && p.EndsOn >= accountingDate
                        && (p.Status != AccountingPeriodStatus.Open || p.IsClosed))
            .FirstOrDefaultAsync(cancellationToken);

        if (blockingPeriod is not null)
        {
            var status = blockingPeriod.Status == AccountingPeriodStatus.Open && blockingPeriod.IsClosed
                ? AccountingPeriodStatus.Closed
                : blockingPeriod.Status;
            throw new InvalidOperationException(
                $"Accounting period '{blockingPeriod.Name}' is {status} and cannot accept postings for {accountingDate:yyyy-MM-dd}.");
        }
    }

    private async Task<FinancialTransaction?> FindExistingTransactionByIdempotencyAsync(
        string tenantId,
        string? idempotencyKey,
        FinanceSourceDocumentType sourceDocumentType,
        string? sourceDocumentId,
        string? paymentId,
        CancellationToken cancellationToken)
    {
        var normalizedKey = NormalizeOptional(idempotencyKey);
        if (normalizedKey is not null)
        {
            var byKey = await _unitOfWork.Finance.FinancialTransactions
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.IdempotencyKey == normalizedKey && !x.IsDeleted, cancellationToken);
            if (byKey is not null) return byKey;
        }

        var normalizedSourceId = NormalizeOptional(sourceDocumentId);
        var normalizedPaymentId = NormalizeOptional(paymentId);
        if (normalizedSourceId is not null && normalizedPaymentId is not null)
        {
            return await _unitOfWork.Finance.FinancialTransactions
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                         && x.SourceDocumentType == sourceDocumentType
                         && x.SourceDocumentId == normalizedSourceId
                         && x.PaymentId == normalizedPaymentId
                         && !x.IsDeleted,
                    cancellationToken);
        }

        return null;
    }

    private static JournalEntryLine CreateJournalLine(string journalId, string ledgerAccountId, FinancialTransaction tx, decimal debit, decimal credit, string? description)
    {
        return new JournalEntryLine
        {
            Id = Guid.NewGuid().ToString(),
            JournalEntryId = journalId,
            LedgerAccountId = ledgerAccountId,
            CostCenterId = tx.CostCenterId,
            BranchId = tx.BranchId,
            DebitAmount = debit,
            CreditAmount = credit,
            Currency = FinanceMoney.CanonicalCurrency,
            ExchangeRateToBase = 1m,
            Description = description,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };
    }

    private async Task<ChartOfAccount> ResolveOffsetLedgerAccountAsync(FinancialTransaction tx, CancellationToken cancellationToken)
    {
        if (tx.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund)
        {
            var contraRevenue = await _unitOfWork.Finance.ChartOfAccounts
                .FirstOrDefaultAsync(x => x.TenantId == tx.TenantId && x.Code == ContraRevenueAccountCode && x.IsActive && !x.IsDeleted, cancellationToken);
            if (contraRevenue is not null) return contraRevenue;

            return await _unitOfWork.Finance.ChartOfAccounts
                .FirstAsync(x => x.TenantId == tx.TenantId && x.Code == RevenueAccountCode && !x.IsDeleted, cancellationToken);
        }

        var code = tx.SourceDocumentType switch
        {
            FinanceSourceDocumentType.SalesOrder => RevenueAccountCode,
            FinanceSourceDocumentType.InventoryAdjustment or FinanceSourceDocumentType.PurchaseOrder or FinanceSourceDocumentType.SupplierInvoice => InventoryAccountCode,
            FinanceSourceDocumentType.Payroll => "5100",
            FinanceSourceDocumentType.RecurringBill => "5200",
            FinanceSourceDocumentType.TaxSettlement => "2200",
            _ => tx.Direction == FinanceTransactionDirection.Debit ? RevenueAccountCode : ExpenseAccountCode
        };

        return await _unitOfWork.Finance.ChartOfAccounts.FirstAsync(x => x.TenantId == tx.TenantId && x.Code == code && !x.IsDeleted, cancellationToken);
    }

    private static FinancialApprovalLog CreateApprovalLog(FinancialTransaction tx, ApprovalDecisionDto request, ApprovalDecision decision) => new()
    {
        Id = Guid.NewGuid().ToString(),
        TenantId = tx.TenantId,
        EntityName = nameof(FinancialTransaction),
        EntityId = tx.Id,
        ApproverUserId = request.ApproverUserId,
        Decision = decision,
        Note = request.Note,
        DecisionDate = DateTime.UtcNow,
        AmountThreshold = tx.Amount,
        CreatedTime = DateTime.UtcNow,
        ModifiedTime = DateTime.UtcNow
    };

    private async Task<string> NextTransactionCodeAsync(string tenantId, CancellationToken cancellationToken)
    {
        var utcNow = DateTime.UtcNow;
        var next = await _unitOfWork.Finance.GetNextSequenceValueAsync(tenantId, TransactionSequenceType, utcNow, cancellationToken);
        return $"FT-{utcNow:yyyyMMdd}-{next:000000}";
    }

    private async Task<string> NextJournalNumberAsync(string tenantId, CancellationToken cancellationToken)
    {
        var utcNow = DateTime.UtcNow;
        var next = await _unitOfWork.Finance.GetNextSequenceValueAsync(tenantId, JournalSequenceType, utcNow, cancellationToken);
        return $"JE-{utcNow:yyyyMMdd}-{next:000000}";
    }

    private static string FormatJournalStatus(JournalEntryStatus status) => status switch
    {
        JournalEntryStatus.Posted => "posted",
        JournalEntryStatus.Reversed => "reversed",
        JournalEntryStatus.PendingApproval => "pending_approval",
        JournalEntryStatus.Rejected => "rejected",
        _ => "draft"
    };

    private static DateTime NormalizePeriodStart(DateTime dt) =>
        DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);

    private static DateTime NormalizePeriodEnd(DateTime dt) =>
        dt.TimeOfDay == TimeSpan.Zero
            ? DateTime.SpecifyKind(dt.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc)
            : (dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime());

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string EscapeJson(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");

    private static AccountingPeriodDto ToAccountingPeriodDto(AccountingPeriod p) => new()
    {
        Id = p.Id,
        TenantId = p.TenantId,
        Name = p.Name,
        StartsOn = p.StartsOn,
        EndsOn = p.EndsOn,
        Status = p.Status,
        IsClosed = p.IsClosed || p.Status != AccountingPeriodStatus.Open,
        ClosedOn = p.ClosedOn,
        ClosedBy = p.ClosedBy,
        LockedOn = p.LockedOn,
        LockedBy = p.LockedBy
    };

    private static JournalEntryDto ToJournalEntryDto(JournalEntry journal) => new()
    {
        Id = journal.Id,
        EntryNumber = journal.JournalNumber,
        Date = journal.AccountingDate.ToString("o"),
        Description = journal.Description ?? string.Empty,
        BranchId = journal.BranchId,
        Status = FormatJournalStatus(journal.Status),
        TotalDebit = journal.Lines.Sum(l => l.DebitAmount),
        TotalCredit = journal.Lines.Sum(l => l.CreditAmount),
        Lines = journal.Lines.Select(l => new JournalEntryLineDto
        {
            Id = l.Id,
            AccountId = l.LedgerAccountId,
            CostCenterId = l.CostCenterId,
            Debit = l.DebitAmount,
            Credit = l.CreditAmount,
            Description = l.Description
        }).ToList(),
        CreatedBy = journal.PostedBy,
        ApprovedBy = journal.PostedBy,
        ReversalOfJournalEntryId = journal.ReversalOfJournalEntryId,
        CreatedAt = journal.CreatedTime.ToString("o")
    };

    private static FinanceBranchType ParseBranchType(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return FinanceBranchType.Supermarket;
        return type.ToLowerInvariant() switch
        {
            "supermarket" => FinanceBranchType.Supermarket,
            "chain_store" or "chainstore" => FinanceBranchType.ChainStore,
            "hypermarket" => FinanceBranchType.Hypermarket,
            "online" or "onlinestore" => FinanceBranchType.OnlineStore,
            "warehouse" => FinanceBranchType.Warehouse,
            "headoffice" => FinanceBranchType.HeadOffice,
            _ => Enum.TryParse<FinanceBranchType>(type, true, out var t) ? t : FinanceBranchType.Supermarket
        };
    }

    private static FinancialTransactionStatus ParseTransactionStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status)) return FinancialTransactionStatus.Completed;
        return status.ToLowerInvariant() switch
        {
            "pending" or "pendingapproval" => FinancialTransactionStatus.PendingApproval,
            "approved" => FinancialTransactionStatus.Approved,
            "completed" => FinancialTransactionStatus.Completed,
            "rejected" => FinancialTransactionStatus.Rejected,
            "scheduled" => FinancialTransactionStatus.Scheduled,
            "cancelled" => FinancialTransactionStatus.Cancelled,
            "reversed" => FinancialTransactionStatus.Reversed,
            _ => Enum.TryParse<FinancialTransactionStatus>(status, true, out var s) ? s : FinancialTransactionStatus.Completed
        };
    }

    private static void ValidateTransactionRequest(CreateFinancialTransactionDto request)
    {
        if (string.IsNullOrWhiteSpace(request.TenantId)) throw new ArgumentException("Tenant id is required.");
        if (string.IsNullOrWhiteSpace(request.FinanceAccountId)) throw new ArgumentException("Finance account id is required.");
        _ = FinanceMoney.Normalize(request.Amount, request.Currency);
    }

    private static FinancialTransactionDto ToTransactionDto(FinancialTransaction x) => new()
    {
        Id = x.Id,
        TenantId = x.TenantId,
        Code = x.Code,
        Status = x.Status,
        SourceDocumentType = x.SourceDocumentType,
        SourceDocumentId = x.SourceDocumentId,
        PaymentId = x.PaymentId,
        IdempotencyKey = x.IdempotencyKey,
        Direction = x.Direction,
        Amount = x.Amount,
        Currency = x.Currency,
        PaymentMethod = x.PaymentMethod,
        FinanceAccountId = x.FinanceAccountId,
        BranchId = x.BranchId,
        CostCenterId = x.CostCenterId,
        JournalEntryId = x.JournalEntryId,
        Category = x.Category,
        CounterpartyId = x.CounterpartyId,
        CounterpartyName = x.CounterpartyName,
        Description = x.Description,
        TransactionDate = x.TransactionDate,
        ApprovedBy = x.ApprovedBy,
        ApprovedOn = x.ApprovedOn,
        IsAutomated = x.IsAutomated
    };
}
