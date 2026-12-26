namespace Application.Services;

public sealed class FinanceService : IFinanceService
{
    private const string RevenueAccountCode = "4000";
    private const string ContraRevenueAccountCode = "4100";
    private const string ShippingRevenueAccountCode = "4200";
    private const string ExpenseAccountCode = "5000";
    private const string CogsAccountCode = "5300";
    private const string CashOverShortAccountCode = "5900";
    private const string InventoryAccountCode = "1300";
    private const string AccountsReceivableAccountCode = "1200";
    private const string AccountsPayableAccountCode = "2100";
    private const string VatPayableAccountCode = "2200";
    private const string CashAccountCode = "1100";
    private const string ArSettlementCategory = "AR Settlement";
    private const string ApSettlementCategory = "AP Settlement";
    private const string TransactionSequenceType = "FT";
    private const string JournalSequenceType = "JE";
    private const string TransferSequenceType = "TR";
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
        _unitOfWork.Finance.EnsureDefaultsSeededAsync(FinanceDefaults.TenantId, forceVerify: false, cancellationToken);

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
            .Where(x => x.Direction == FinanceTransactionDirection.Debit
                        && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund
                        && x.SourceDocumentType != FinanceSourceDocumentType.BankTransfer
                        && x.Category != ArSettlementCategory)
            .SumAsync(x => x.Amount, cancellationToken);
        var refunds = await tx
            .Where(x => x.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund && x.Direction == FinanceTransactionDirection.Credit)
            .SumAsync(x => x.Amount, cancellationToken);
        var expense = await tx
            .Where(x => x.Direction == FinanceTransactionDirection.Credit
                        && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund
                        && x.SourceDocumentType != FinanceSourceDocumentType.BankTransfer
                        && x.Category != ApSettlementCategory)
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
                GrossIncome = g.Where(x => x.Direction == FinanceTransactionDirection.Debit
                                             && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund
                                             && x.SourceDocumentType != FinanceSourceDocumentType.BankTransfer
                                             && x.Category != ArSettlementCategory).Sum(x => x.Amount),
                Refunds = g.Where(x => x.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund && x.Direction == FinanceTransactionDirection.Credit).Sum(x => x.Amount),
                Expense = g.Where(x => x.Direction == FinanceTransactionDirection.Credit
                                         && x.SourceDocumentType != FinanceSourceDocumentType.CustomerRefund
                                         && x.SourceDocumentType != FinanceSourceDocumentType.BankTransfer
                                         && x.Category != ApSettlementCategory).Sum(x => x.Amount)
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
    public async Task<OnlineStoreFinanceDefaultsDto> ResolveOnlineStoreDefaultsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        await EnsureDefaultsForTenantAsync(normalizedTenantId, cancellationToken);

        var onlineBranch = await _unitOfWork.Finance.FinanceBranches
            .Where(b => b.TenantId == normalizedTenantId && b.Type == FinanceBranchType.OnlineStore && b.IsActive && !b.IsDeleted)
            .OrderBy(b => b.Code)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"No active OnlineStore branch is configured for tenant '{normalizedTenantId}'.");

        var gatewayAccount = await _unitOfWork.Finance.FinanceAccounts
            .Where(a => a.TenantId == normalizedTenantId && a.BranchId == onlineBranch.Id && a.Type == FinanceAccountType.PaymentGateway && a.IsActive && !a.IsDeleted)
            .OrderBy(a => a.Name)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await _unitOfWork.Finance.FinanceAccounts
                .Where(a => a.TenantId == normalizedTenantId && a.BranchId == onlineBranch.Id && a.IsActive && !a.IsDeleted)
                .OrderBy(a => a.Name)
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"No active payment gateway finance account is configured for online branch '{onlineBranch.Name}'.");

        return new OnlineStoreFinanceDefaultsDto
        {
            BranchId = onlineBranch.Id,
            BranchName = onlineBranch.Name,
            FinanceAccountId = gatewayAccount.Id,
            FinanceAccountName = gatewayAccount.Name
        };
    }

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
            var batchSplitTotals = new Dictionary<(string TenantId, string OrderId), (decimal Revenue, decimal Shipping, decimal Tax)>();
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
                    var existingTxPaid = await _unitOfWork.Finance.FinancialTransactions
                        .Where(x => x.TenantId == tenantId
                                    && x.SourceDocumentType == FinanceSourceDocumentType.SalesOrder
                                    && x.SourceDocumentId == order.Id
                                    && x.Status == FinancialTransactionStatus.Completed
                                    && !x.IsDeleted)
                        .SumAsync(x => x.Amount, ct);
                    var existingArPaid = await _unitOfWork.Finance.CustomerReceivables
                        .Where(x => x.TenantId == tenantId && x.OrderId == order.Id && !x.IsDeleted)
                        .SumAsync(x => x.OriginalAmount, ct);
                    existingPaid = existingTxPaid + existingArPaid;
                    existingPaidByKey[orderKey] = existingPaid;
                }

                var newTotalForOrder = batchPaidByKey.GetValueOrDefault(orderKey) + canonicalAmount;
                if (existingPaid + newTotalForOrder > orderFinalAmount)
                {
                    throw new InvalidOperationException(
                        $"Total completed payments and credit ({existingPaid + newTotalForOrder}) for order '{order.Id}' would exceed order final amount ({orderFinalAmount}).");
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
                    AutoPost = false
                };

                var tx = await BuildAndPostTransactionAsync(createDto, ct);
                var split = await ComputeOrderRevenueSplitAsync(tenantId, order, canonicalAmount, batchSplitTotals, ct);
                await PostSalesOrderTransactionWithSplitAsync(tx, split, ResolveCurrentUserId(), ct);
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

    // Cash Registers & Cashier Shifts (POS)
    public async Task<IReadOnlyList<CashRegisterDto>> GetRegistersAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var q = _unitOfWork.Finance.CashRegisters
            .Where(r => r.TenantId == normalizedTenantId && !r.IsDeleted);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            q = q.Where(r => r.BranchId == branchId);
        }

        return await q
            .OrderBy(r => r.BranchId).ThenBy(r => r.Code)
            .Select(r => new CashRegisterDto
            {
                Id = r.Id,
                TenantId = r.TenantId,
                BranchId = r.BranchId,
                BranchName = r.Branch.Name,
                Name = r.Name,
                Code = r.Code,
                FinanceAccountId = r.FinanceAccountId,
                FinanceAccountName = r.FinanceAccount.Name,
                IsActive = r.IsActive
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<CashRegisterDto> CreateRegisterAsync(CreateCashRegisterDto request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.BranchId)) throw new ArgumentException("Branch ID is required.");
        if (string.IsNullOrWhiteSpace(request.Name)) throw new ArgumentException("Register name is required.");
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("Register code is required.");
        if (string.IsNullOrWhiteSpace(request.FinanceAccountId)) throw new ArgumentException("Finance account ID is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var code = request.Code.Trim().ToUpperInvariant();
        if (await _unitOfWork.Finance.CashRegisters.AnyAsync(r => r.TenantId == tenantId && r.Code == code && !r.IsDeleted, cancellationToken))
        {
            throw new InvalidOperationException($"Cash register with code '{code}' already exists.");
        }

        var branch = await _unitOfWork.Finance.FinanceBranches
            .FirstOrDefaultAsync(b => b.Id == request.BranchId.Trim() && b.TenantId == tenantId && !b.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException($"Branch '{request.BranchId}' was not found.");
        if (!branch.IsActive)
        {
            throw new InvalidOperationException($"Branch '{branch.Name}' is inactive and cannot own a cash register.");
        }

        var account = await _unitOfWork.Finance.FinanceAccounts
            .FirstOrDefaultAsync(a => a.Id == request.FinanceAccountId.Trim() && a.TenantId == tenantId && !a.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException($"Finance account '{request.FinanceAccountId}' was not found.");
        if (!account.IsActive)
        {
            throw new InvalidOperationException($"Finance account '{account.Name}' is inactive.");
        }
        if (!string.IsNullOrWhiteSpace(account.BranchId) && !string.Equals(account.BranchId, branch.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Finance account '{account.Name}' does not belong to branch '{branch.Name}'.");
        }

        var now = DateTime.UtcNow;
        var register = new CashRegister
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            BranchId = branch.Id,
            Name = request.Name.Trim(),
            Code = code,
            FinanceAccountId = account.Id,
            IsActive = request.IsActive,
            CreatedTime = now,
            ModifiedTime = now
        };

        await _unitOfWork.Finance.AddCashRegisterAsync(register, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new CashRegisterDto
        {
            Id = register.Id,
            TenantId = register.TenantId,
            BranchId = register.BranchId,
            BranchName = branch.Name,
            Name = register.Name,
            Code = register.Code,
            FinanceAccountId = register.FinanceAccountId,
            FinanceAccountName = account.Name,
            IsActive = register.IsActive
        };
    }

    public async Task<CashRegisterDto?> UpdateRegisterAsync(string id, UpdateCashRegisterDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var register = await _unitOfWork.Finance.GetCashRegisterForUpdateAsync(id, normalizedTenantId, cancellationToken);
        if (register is null) return null;

        if (!string.IsNullOrWhiteSpace(request.Name)) register.Name = request.Name.Trim();
        if (!string.IsNullOrWhiteSpace(request.Code))
        {
            var newCode = request.Code.Trim().ToUpperInvariant();
            var exists = await _unitOfWork.Finance.CashRegisters.AnyAsync(
                r => r.TenantId == normalizedTenantId && r.Code == newCode && r.Id != register.Id && !r.IsDeleted,
                cancellationToken);
            if (exists) throw new InvalidOperationException($"Cash register with code '{newCode}' already exists.");
            register.Code = newCode;
        }
        if (!string.IsNullOrWhiteSpace(request.FinanceAccountId))
        {
            var account = await _unitOfWork.Finance.FinanceAccounts
                .FirstOrDefaultAsync(a => a.Id == request.FinanceAccountId.Trim() && a.TenantId == normalizedTenantId && !a.IsDeleted, cancellationToken)
                ?? throw new KeyNotFoundException($"Finance account '{request.FinanceAccountId}' was not found.");
            if (!account.IsActive) throw new InvalidOperationException($"Finance account '{account.Name}' is inactive.");
            if (!string.IsNullOrWhiteSpace(account.BranchId) && !string.Equals(account.BranchId, register.BranchId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Finance account '{account.Name}' does not belong to the register's branch.");
            }
            register.FinanceAccountId = account.Id;
        }
        if (request.IsActive.HasValue) register.IsActive = request.IsActive.Value;

        register.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        var branchName = await _unitOfWork.Finance.FinanceBranches.Where(b => b.Id == register.BranchId).Select(b => b.Name).FirstOrDefaultAsync(cancellationToken);
        var accountName = await _unitOfWork.Finance.FinanceAccounts.Where(a => a.Id == register.FinanceAccountId).Select(a => a.Name).FirstOrDefaultAsync(cancellationToken);
        return new CashRegisterDto
        {
            Id = register.Id,
            TenantId = register.TenantId,
            BranchId = register.BranchId,
            BranchName = branchName,
            Name = register.Name,
            Code = register.Code,
            FinanceAccountId = register.FinanceAccountId,
            FinanceAccountName = accountName,
            IsActive = register.IsActive
        };
    }

    public async Task<IReadOnlyList<CashierShiftDto>> GetShiftsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, string? registerId = null, CashierShiftStatus? status = null, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var q = _unitOfWork.Finance.CashierShifts
            .Where(s => s.TenantId == normalizedTenantId && !s.IsDeleted);

        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all") q = q.Where(s => s.BranchId == branchId);
        if (!string.IsNullOrWhiteSpace(registerId) && registerId != "all") q = q.Where(s => s.RegisterId == registerId);
        if (status.HasValue) q = q.Where(s => s.Status == status.Value);

        return await q
            .OrderByDescending(s => s.OpenedAt)
            .Select(s => new CashierShiftDto
            {
                Id = s.Id,
                TenantId = s.TenantId,
                RegisterId = s.RegisterId,
                RegisterName = s.Register.Name,
                BranchId = s.BranchId,
                BranchName = s.Branch.Name,
                CashierUserId = s.CashierUserId,
                OpenedAt = s.OpenedAt,
                ClosedAt = s.ClosedAt,
                OpeningFloat = s.OpeningFloat,
                ExpectedCash = s.ExpectedCash,
                CountedCash = s.CountedCash,
                Variance = s.Variance,
                Status = s.Status,
                ClosingNotes = s.ClosingNotes,
                VarianceJournalEntryId = s.VarianceJournalEntryId
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<CashierShiftDto> OpenShiftAsync(OpenCashierShiftDto request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.RegisterId)) throw new ArgumentException("Register ID is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var normalizedFloat = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.OpeningFloat, request.Currency), request.Currency);
        var cashierUserId = ResolveCurrentUserId(request.CashierUserId);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var register = await _unitOfWork.Finance.CashRegisters
                .FirstOrDefaultAsync(r => r.Id == request.RegisterId.Trim() && r.TenantId == tenantId && !r.IsDeleted, ct)
                ?? throw new KeyNotFoundException($"Cash register '{request.RegisterId}' was not found.");
            if (!register.IsActive)
            {
                throw new InvalidOperationException($"Cash register '{register.Name}' is inactive.");
            }

            var branch = await _unitOfWork.Finance.FinanceBranches
                .FirstOrDefaultAsync(b => b.Id == register.BranchId && b.TenantId == tenantId && !b.IsDeleted, ct)
                ?? throw new KeyNotFoundException($"Branch '{register.BranchId}' was not found.");
            if (!branch.IsActive)
            {
                throw new InvalidOperationException($"Branch '{branch.Name}' is inactive.");
            }

            var hasOpenShift = await _unitOfWork.Finance.CashierShifts.AnyAsync(
                s => s.RegisterId == register.Id && s.Status == CashierShiftStatus.Open && !s.IsDeleted,
                ct);
            if (hasOpenShift)
            {
                throw new InvalidOperationException($"Cash register '{register.Name}' already has an open shift.");
            }

            var now = DateTime.UtcNow;
            var shift = new CashierShift
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                RegisterId = register.Id,
                BranchId = branch.Id,
                CashierUserId = cashierUserId,
                OpenedAt = now,
                OpeningFloat = normalizedFloat,
                ExpectedCash = normalizedFloat,
                Status = CashierShiftStatus.Open,
                CreatedTime = now,
                ModifiedTime = now
            };

            await _unitOfWork.Finance.AddCashierShiftAsync(shift, ct);
            await _unitOfWork.SaveChangesAsync();

            return new CashierShiftDto
            {
                Id = shift.Id,
                TenantId = shift.TenantId,
                RegisterId = shift.RegisterId,
                RegisterName = register.Name,
                BranchId = shift.BranchId,
                BranchName = branch.Name,
                CashierUserId = shift.CashierUserId,
                OpenedAt = shift.OpenedAt,
                OpeningFloat = shift.OpeningFloat,
                ExpectedCash = shift.ExpectedCash,
                Status = shift.Status
            };
        }, cancellationToken);
    }

    public async Task<CashShiftMovementDto> RecordShiftCashMovementAsync(string shiftId, CashShiftMovementRequestDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(shiftId)) throw new ArgumentException("Shift ID is required.");
        if (request is null) throw new ArgumentNullException(nameof(request));

        var normalizedAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount, request.Currency), request.Currency);
        if (normalizedAmount <= 0m) throw new ArgumentException("Cash movement amount must be greater than zero.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var actor = ResolveCurrentUserId(request.PerformedBy);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var shift = await _unitOfWork.Finance.GetCashierShiftForUpdateAsync(shiftId.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Cashier shift '{shiftId}' was not found.");
            if (shift.Status != CashierShiftStatus.Open)
            {
                throw new InvalidOperationException($"Cannot record cash movement on shift '{shift.Id}' in '{shift.Status}' status.");
            }

            var liveReport = await BuildShiftReportAsync(shift, isZReport: false, ct);
            if (request.Type == CashShiftMovementType.CashDrop && normalizedAmount > liveReport.ExpectedCash)
            {
                throw new InvalidOperationException(
                    $"Cash drop amount ({normalizedAmount}) exceeds expected drawer cash ({liveReport.ExpectedCash}).");
            }

            var now = DateTime.UtcNow;
            string? journalEntryId = null;
            string? counterpartyAccountId = NormalizeOptional(request.DestinationAccountId);

            if (counterpartyAccountId is not null)
            {
                var sourceId = request.Type == CashShiftMovementType.CashDrop
                    ? shift.Register.FinanceAccountId
                    : counterpartyAccountId;
                var destinationId = request.Type == CashShiftMovementType.CashDrop
                    ? counterpartyAccountId
                    : shift.Register.FinanceAccountId;

                var transfer = await CreateInterBranchTransferCoreAsync(
                    new CreateInterBranchTransferDto
                    {
                        TenantId = tenantId,
                        SourceAccountId = sourceId,
                        DestinationAccountId = destinationId,
                        Amount = normalizedAmount,
                        Currency = FinanceMoney.CanonicalCurrency,
                        Description = string.IsNullOrWhiteSpace(request.Reason)
                            ? $"Shift {shift.Id} {request.Type}"
                            : request.Reason.Trim(),
                        TransferDate = now
                    },
                    actor,
                    ct);
                journalEntryId = transfer.JournalEntryId;
            }

            var movement = new CashShiftMovement
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                ShiftId = shift.Id,
                Type = request.Type,
                Amount = normalizedAmount,
                Currency = FinanceMoney.CanonicalCurrency,
                CounterpartyAccountId = counterpartyAccountId,
                JournalEntryId = journalEntryId,
                Reason = NormalizeOptional(request.Reason),
                PerformedBy = actor,
                OccurredAt = now,
                CreatedTime = now,
                ModifiedTime = now
            };

            var expectedAfter = request.Type == CashShiftMovementType.CashIn
                ? liveReport.ExpectedCash + normalizedAmount
                : liveReport.ExpectedCash - normalizedAmount;

            shift.ExpectedCash = FinanceMoney.NormalizeSigned(expectedAfter, FinanceMoney.CanonicalCurrency);
            shift.ModifiedTime = now;

            await _unitOfWork.Finance.AddCashShiftMovementAsync(movement, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

            return new CashShiftMovementDto
            {
                Id = movement.Id,
                ShiftId = movement.ShiftId,
                Type = movement.Type,
                Amount = movement.Amount,
                Currency = movement.Currency,
                CounterpartyAccountId = movement.CounterpartyAccountId,
                JournalEntryId = movement.JournalEntryId,
                Reason = movement.Reason,
                PerformedBy = movement.PerformedBy,
                OccurredAt = movement.OccurredAt,
                ExpectedCashAfter = shift.ExpectedCash
            };
        }, cancellationToken);
    }

    public async Task<ShiftReportDto?> GetShiftXReportAsync(string shiftId, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var shift = await _unitOfWork.Finance.CashierShifts
            .Include(s => s.Register)
            .Include(s => s.Branch)
            .Include(s => s.Movements.Where(m => !m.IsDeleted))
            .FirstOrDefaultAsync(s => s.Id == shiftId && s.TenantId == normalizedTenantId && !s.IsDeleted, cancellationToken);
        if (shift is null) return null;

        return await BuildShiftReportAsync(shift, isZReport: shift.Status != CashierShiftStatus.Open, cancellationToken);
    }

    public async Task<ShiftReportDto> CloseShiftAsync(string shiftId, CloseCashierShiftDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(shiftId)) throw new ArgumentException("Shift ID is required.");
        if (request is null) throw new ArgumentNullException(nameof(request));

        var countedCash = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.CountedCash, request.Currency), request.Currency);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var actor = ResolveCurrentUserId(request.ClosedBy);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var shift = await _unitOfWork.Finance.GetCashierShiftForUpdateAsync(shiftId.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Cashier shift '{shiftId}' was not found.");
            if (shift.Status != CashierShiftStatus.Open)
            {
                throw new InvalidOperationException($"Cashier shift '{shift.Id}' is already {shift.Status}.");
            }

            var report = await BuildShiftReportAsync(shift, isZReport: true, ct);
            var now = DateTime.UtcNow;
            var variance = FinanceMoney.NormalizeSigned(countedCash - report.ExpectedCash, FinanceMoney.CanonicalCurrency);

            shift.ExpectedCash = report.ExpectedCash;
            shift.CountedCash = countedCash;
            shift.Variance = variance;
            shift.ClosedAt = now;
            shift.ClosingNotes = NormalizeOptional(request.ClosingNotes);
            shift.Status = CashierShiftStatus.Closed;
            shift.ModifiedTime = now;

            if (variance != 0m)
            {
                var registerAccount = await _unitOfWork.Finance.FinanceAccounts
                    .FirstOrDefaultAsync(a => a.Id == shift.Register.FinanceAccountId && a.TenantId == tenantId && !a.IsDeleted, ct)
                    ?? throw new KeyNotFoundException($"Register finance account '{shift.Register.FinanceAccountId}' was not found.");

                var cashOverShortAccount = await _unitOfWork.Finance.ChartOfAccounts
                    .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Code == CashOverShortAccountCode && !a.IsDeleted, ct)
                    ?? throw new InvalidOperationException($"Chart of account '{CashOverShortAccountCode}' (Cash Over/Short) was not found for tenant '{tenantId}'.");

                var absVariance = Math.Abs(variance);
                var varianceJournalRequest = new CreateJournalEntryDto
                {
                    TenantId = tenantId,
                    BranchId = shift.BranchId,
                    Date = now.ToString("o"),
                    Description = variance > 0m
                        ? $"Cash overage on Z-report close for shift {shift.Id} (register {shift.Register.Code})"
                        : $"Cash shortage on Z-report close for shift {shift.Id} (register {shift.Register.Code})",
                    Currency = FinanceMoney.CanonicalCurrency,
                    Lines = variance > 0m
                        ? new List<CreateJournalEntryLineDto>
                        {
                            new() { AccountId = registerAccount.LedgerAccountId, FinanceAccountId = registerAccount.Id, Debit = absVariance, Credit = 0m, Description = "Cash overage" },
                            new() { AccountId = cashOverShortAccount.Id, Debit = 0m, Credit = absVariance, Description = "Cash Over/Short (over)" }
                        }
                        : new List<CreateJournalEntryLineDto>
                        {
                            new() { AccountId = cashOverShortAccount.Id, Debit = absVariance, Credit = 0m, Description = "Cash Over/Short (short)" },
                            new() { AccountId = registerAccount.LedgerAccountId, FinanceAccountId = registerAccount.Id, Debit = 0m, Credit = absVariance, Description = "Cash shortage" }
                        }
                };

                var varianceJournal = await CreateJournalEntryCoreAsync(
                    varianceJournalRequest,
                    FinanceSourceDocumentType.ManualJournal,
                    shift.Id,
                    actor,
                    ct);
                shift.VarianceJournalEntryId = varianceJournal.Id;
            }

            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

            report.Status = shift.Status;
            report.ClosedAt = shift.ClosedAt;
            report.CountedCash = shift.CountedCash;
            report.Variance = shift.Variance;
            report.VarianceJournalEntryId = shift.VarianceJournalEntryId;
            report.ClosingNotes = shift.ClosingNotes;
            report.IsZReport = true;
            return report;
        }, cancellationToken);
    }

    public async Task<CashierShiftDto?> ReconcileShiftAsync(string shiftId, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var shift = await _unitOfWork.Finance.GetCashierShiftForUpdateAsync(shiftId, normalizedTenantId, cancellationToken);
        if (shift is null) return null;
        if (shift.Status != CashierShiftStatus.Closed)
        {
            throw new InvalidOperationException("Only closed shifts can be marked as reconciled.");
        }

        shift.Status = CashierShiftStatus.Reconciled;
        shift.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();

        return new CashierShiftDto
        {
            Id = shift.Id,
            TenantId = shift.TenantId,
            RegisterId = shift.RegisterId,
            RegisterName = shift.Register?.Name,
            BranchId = shift.BranchId,
            BranchName = shift.Branch?.Name,
            CashierUserId = shift.CashierUserId,
            OpenedAt = shift.OpenedAt,
            ClosedAt = shift.ClosedAt,
            OpeningFloat = shift.OpeningFloat,
            ExpectedCash = shift.ExpectedCash,
            CountedCash = shift.CountedCash,
            Variance = shift.Variance,
            Status = shift.Status,
            ClosingNotes = shift.ClosingNotes,
            VarianceJournalEntryId = shift.VarianceJournalEntryId
        };
    }

    private async Task<ShiftReportDto> BuildShiftReportAsync(CashierShift shift, bool isZReport, CancellationToken cancellationToken)
    {
        var orders = await _unitOfWork.Orders.GetAllAsync(q => q
            .Where(o => o.CashierShiftId == shift.Id && !o.IsDeleted && o.Status != OrderStatus.Cancelled)
            .Include(o => o.Payments));

        var orderList = orders.ToList();
        var orderIds = orderList.Select(o => o.Id).ToList();

        decimal cashSales = 0m, cardPosSales = 0m, walletSales = 0m, bankTransferSales = 0m, creditSales = 0m;
        foreach (var payment in orderList.SelectMany(o => o.Payments).Where(p => !p.IsDeleted))
        {
            if (payment.Method == PaymentMethod.Credit)
            {
                if (payment.Status != PaymentStatus.Failed) creditSales += payment.Amount;
                continue;
            }

            if (payment.Status != PaymentStatus.Completed) continue;

            switch (payment.Method)
            {
                case PaymentMethod.Cash:
                    cashSales += payment.Amount;
                    break;
                case PaymentMethod.Card:
                    cardPosSales += payment.Amount;
                    break;
                case PaymentMethod.Wallet:
                case PaymentMethod.DigiPay:
                case PaymentMethod.SnappPay:
                    walletSales += payment.Amount;
                    break;
                case PaymentMethod.BankTransfer:
                    bankTransferSales += payment.Amount;
                    break;
            }
        }

        decimal cashRefunds = 0m, totalRefunds = 0m;
        if (orderIds.Count > 0)
        {
            var refundTxs = await _unitOfWork.Finance.FinancialTransactions
                .Where(t => t.TenantId == shift.TenantId
                            && t.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund
                            && t.Status == FinancialTransactionStatus.Completed
                            && t.SourceDocumentId != null
                            && orderIds.Contains(t.SourceDocumentId)
                            && !t.IsDeleted)
                .Select(t => new { t.PaymentMethod, t.Amount })
                .ToListAsync(cancellationToken);

            totalRefunds = refundTxs.Sum(r => r.Amount);
            cashRefunds = refundTxs.Where(r => r.PaymentMethod == FinancePaymentMethod.Cash).Sum(r => r.Amount);
        }

        var movements = shift.Movements
            .Where(m => !m.IsDeleted)
            .OrderBy(m => m.OccurredAt)
            .ToList();

        var cashInTotal = movements.Where(m => m.Type == CashShiftMovementType.CashIn).Sum(m => m.Amount);
        var cashDropTotal = movements.Where(m => m.Type == CashShiftMovementType.CashDrop).Sum(m => m.Amount);
        var grossSales = cashSales + cardPosSales + walletSales + bankTransferSales + creditSales;
        var expectedCash = FinanceMoney.NormalizeSigned(
            shift.OpeningFloat + cashSales + cashInTotal - cashDropTotal - cashRefunds,
            FinanceMoney.CanonicalCurrency);

        return new ShiftReportDto
        {
            ShiftId = shift.Id,
            RegisterId = shift.RegisterId,
            RegisterName = shift.Register?.Name,
            BranchId = shift.BranchId,
            BranchName = shift.Branch?.Name,
            CashierUserId = shift.CashierUserId,
            Status = shift.Status,
            IsZReport = isZReport,
            OpenedAt = shift.OpenedAt,
            ClosedAt = shift.ClosedAt,
            GeneratedAt = DateTime.UtcNow,
            OrderCount = orderList.Count,
            OpeningFloat = shift.OpeningFloat,
            CashSales = cashSales,
            CardPosSales = cardPosSales,
            WalletSales = walletSales,
            BankTransferSales = bankTransferSales,
            CreditSales = creditSales,
            GrossSales = grossSales,
            CashRefunds = cashRefunds,
            TotalRefunds = totalRefunds,
            NetSales = grossSales - totalRefunds,
            CashInTotal = cashInTotal,
            CashDropTotal = cashDropTotal,
            ExpectedCash = expectedCash,
            CountedCash = shift.CountedCash,
            Variance = shift.Variance,
            VarianceJournalEntryId = shift.VarianceJournalEntryId,
            ClosingNotes = shift.ClosingNotes,
            Currency = FinanceMoney.CanonicalCurrency,
            Movements = movements.Select(m => new CashShiftMovementDto
            {
                Id = m.Id,
                ShiftId = m.ShiftId,
                Type = m.Type,
                Amount = m.Amount,
                Currency = m.Currency,
                CounterpartyAccountId = m.CounterpartyAccountId,
                JournalEntryId = m.JournalEntryId,
                Reason = m.Reason,
                PerformedBy = m.PerformedBy,
                OccurredAt = m.OccurredAt,
                ExpectedCashAfter = expectedCash
            }).ToList()
        };
    }

    // Inter-Branch Transfers
    public async Task<IReadOnlyList<InterBranchTransferResultDto>> GetTransfersAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var txs = await _unitOfWork.Finance.FinancialTransactions
            .Where(t => t.TenantId == normalizedTenantId
                        && t.SourceDocumentType == FinanceSourceDocumentType.BankTransfer
                        && t.SourceDocumentId != null
                        && !t.IsDeleted)
            .OrderByDescending(t => t.TransactionDate)
            .ToListAsync(cancellationToken);

        var journalIds = txs.Where(t => t.JournalEntryId != null).Select(t => t.JournalEntryId!).Distinct().ToList();
        var journals = await _unitOfWork.Finance.JournalEntries
            .Where(j => journalIds.Contains(j.Id))
            .ToDictionaryAsync(j => j.Id, j => j.JournalNumber, cancellationToken);

        return txs
            .GroupBy(t => t.SourceDocumentId!, StringComparer.Ordinal)
            .Select(g =>
            {
                var outTx = g.FirstOrDefault(x => x.Direction == FinanceTransactionDirection.Credit);
                var inTx = g.FirstOrDefault(x => x.Direction == FinanceTransactionDirection.Debit);
                if (outTx is null || inTx is null) return null;
                if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all"
                    && outTx.BranchId != branchId && inTx.BranchId != branchId)
                {
                    return null;
                }

                return new InterBranchTransferResultDto
                {
                    TransferReference = g.Key,
                    JournalEntryId = outTx.JournalEntryId ?? inTx.JournalEntryId ?? string.Empty,
                    JournalNumber = (outTx.JournalEntryId != null && journals.TryGetValue(outTx.JournalEntryId, out var jn)) ? jn : string.Empty,
                    SourceTransactionId = outTx.Id,
                    DestinationTransactionId = inTx.Id,
                    SourceAccountId = outTx.FinanceAccountId,
                    SourceBranchId = outTx.BranchId,
                    DestinationAccountId = inTx.FinanceAccountId,
                    DestinationBranchId = inTx.BranchId,
                    Amount = outTx.Amount,
                    Currency = outTx.Currency,
                    TransferDate = outTx.TransactionDate,
                    Description = outTx.Description
                };
            })
            .Where(x => x is not null)
            .Cast<InterBranchTransferResultDto>()
            .OrderByDescending(x => x.TransferDate)
            .ToList();
    }

    public async Task<InterBranchTransferResultDto> CreateInterBranchTransferAsync(CreateInterBranchTransferDto request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
            await CreateInterBranchTransferCoreAsync(request, ResolveCurrentUserId(), ct), cancellationToken);
    }

    private async Task<InterBranchTransferResultDto> CreateInterBranchTransferCoreAsync(
        CreateInterBranchTransferDto request,
        string actor,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SourceAccountId)) throw new ArgumentException("Source account ID is required.");
        if (string.IsNullOrWhiteSpace(request.DestinationAccountId)) throw new ArgumentException("Destination account ID is required.");
        if (string.Equals(request.SourceAccountId.Trim(), request.DestinationAccountId.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Source and destination accounts must be different.");
        }

        var normalizedAmount = FinanceMoney.Normalize(request.Amount, request.Currency);
        if (normalizedAmount <= 0m) throw new ArgumentException("Transfer amount must be greater than zero.");
        var canonicalAmount = FinanceMoney.ToCanonical(normalizedAmount, request.Currency);

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        var transferDate = request.TransferDate ?? DateTime.UtcNow;
        var baseIdemKey = NormalizeOptional(request.IdempotencyKey);

        if (baseIdemKey is not null)
        {
            var existingOut = await _unitOfWork.Finance.FinancialTransactions
                .FirstOrDefaultAsync(t => t.TenantId == tenantId && t.IdempotencyKey == $"{baseIdemKey}:out" && !t.IsDeleted, cancellationToken);
            var existingIn = await _unitOfWork.Finance.FinancialTransactions
                .FirstOrDefaultAsync(t => t.TenantId == tenantId && t.IdempotencyKey == $"{baseIdemKey}:in" && !t.IsDeleted, cancellationToken);
            if (existingOut is not null && existingIn is not null)
            {
                var srcAcc = await _unitOfWork.Finance.FinanceAccounts.FirstAsync(a => a.Id == existingOut.FinanceAccountId, cancellationToken);
                var dstAcc = await _unitOfWork.Finance.FinanceAccounts.FirstAsync(a => a.Id == existingIn.FinanceAccountId, cancellationToken);
                var jn = existingOut.JournalEntryId is not null
                    ? await _unitOfWork.Finance.JournalEntries.Where(j => j.Id == existingOut.JournalEntryId).Select(j => j.JournalNumber).FirstOrDefaultAsync(cancellationToken) ?? string.Empty
                    : string.Empty;
                return new InterBranchTransferResultDto
                {
                    TransferReference = existingOut.SourceDocumentId ?? string.Empty,
                    JournalEntryId = existingOut.JournalEntryId ?? string.Empty,
                    JournalNumber = jn,
                    SourceTransactionId = existingOut.Id,
                    DestinationTransactionId = existingIn.Id,
                    SourceAccountId = existingOut.FinanceAccountId,
                    SourceBranchId = existingOut.BranchId,
                    SourceNewBalance = srcAcc.CurrentBalance,
                    DestinationAccountId = existingIn.FinanceAccountId,
                    DestinationBranchId = existingIn.BranchId,
                    DestinationNewBalance = dstAcc.CurrentBalance,
                    Amount = existingOut.Amount,
                    Currency = existingOut.Currency,
                    TransferDate = existingOut.TransactionDate,
                    Description = existingOut.Description
                };
            }
        }

        await EnsureAccountingPeriodOpenAsync(tenantId, transferDate, cancellationToken);

        var sourceAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.SourceAccountId.Trim(), tenantId, cancellationToken)
            ?? throw new KeyNotFoundException($"Source finance account '{request.SourceAccountId}' was not found.");
        var destinationAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.DestinationAccountId.Trim(), tenantId, cancellationToken)
            ?? throw new KeyNotFoundException($"Destination finance account '{request.DestinationAccountId}' was not found.");

        if (!sourceAccount.IsActive) throw new InvalidOperationException($"Source account '{sourceAccount.Name}' is inactive.");
        if (!destinationAccount.IsActive) throw new InvalidOperationException($"Destination account '{destinationAccount.Name}' is inactive.");
        if (sourceAccount.Currency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            throw new InvalidOperationException($"Source account '{sourceAccount.Name}' currency '{sourceAccount.Currency}' requires an explicit exchange rate.");
        }
        if (destinationAccount.Currency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            throw new InvalidOperationException($"Destination account '{destinationAccount.Name}' currency '{destinationAccount.Currency}' requires an explicit exchange rate.");
        }

        var ledgerIds = new[] { sourceAccount.LedgerAccountId, destinationAccount.LedgerAccountId }.Distinct(StringComparer.Ordinal).ToList();
        var chartAccounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == tenantId && ledgerIds.Contains(a.Id) && !a.IsDeleted)
            .ToDictionaryAsync(a => a.Id, StringComparer.Ordinal, cancellationToken);

        if (!chartAccounts.TryGetValue(sourceAccount.LedgerAccountId, out var srcLedger) || !srcLedger.IsActive || !srcLedger.IsPostingAllowed)
        {
            throw new InvalidOperationException($"Source ledger account for '{sourceAccount.Name}' does not allow postings.");
        }
        if (!chartAccounts.TryGetValue(destinationAccount.LedgerAccountId, out var dstLedger) || !dstLedger.IsActive || !dstLedger.IsPostingAllowed)
        {
            throw new InvalidOperationException($"Destination ledger account for '{destinationAccount.Name}' does not allow postings.");
        }

        var utcNow = DateTime.UtcNow;
        var transferRef = !string.IsNullOrWhiteSpace(request.TransferReference)
            ? request.TransferReference.Trim()
            : $"TR-{utcNow:yyyyMMdd}-{await _unitOfWork.Finance.GetNextSequenceValueAsync(tenantId, TransferSequenceType, utcNow, cancellationToken):000000}";

        var description = string.IsNullOrWhiteSpace(request.Description)
            ? $"Inter-branch transfer {transferRef}: {sourceAccount.Name} -> {destinationAccount.Name}"
            : request.Description.Trim();

        var journal = new JournalEntry
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            JournalNumber = await NextJournalNumberAsync(tenantId, cancellationToken),
            AccountingDate = transferDate,
            Status = JournalEntryStatus.Posted,
            SourceDocumentType = FinanceSourceDocumentType.BankTransfer,
            SourceDocumentId = transferRef,
            BranchId = sourceAccount.BranchId,
            Description = description,
            PostedOn = utcNow,
            PostedBy = actor,
            CreatedTime = utcNow,
            ModifiedTime = utcNow
        };

        journal.Lines.Add(new JournalEntryLine
        {
            Id = Guid.NewGuid().ToString(),
            JournalEntryId = journal.Id,
            LedgerAccountId = dstLedger.Id,
            BranchId = destinationAccount.BranchId,
            DebitAmount = canonicalAmount,
            CreditAmount = 0m,
            Currency = FinanceMoney.CanonicalCurrency,
            ExchangeRateToBase = 1m,
            Description = $"Transfer in ({transferRef}) to {destinationAccount.Name}",
            CreatedTime = utcNow,
            ModifiedTime = utcNow
        });

        journal.Lines.Add(new JournalEntryLine
        {
            Id = Guid.NewGuid().ToString(),
            JournalEntryId = journal.Id,
            LedgerAccountId = srcLedger.Id,
            BranchId = sourceAccount.BranchId,
            DebitAmount = 0m,
            CreditAmount = canonicalAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            ExchangeRateToBase = 1m,
            Description = $"Transfer out ({transferRef}) from {sourceAccount.Name}",
            CreatedTime = utcNow,
            ModifiedTime = utcNow
        });

        var outTx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = await NextTransactionCodeAsync(tenantId, cancellationToken),
            Status = FinancialTransactionStatus.Completed,
            SourceDocumentType = FinanceSourceDocumentType.BankTransfer,
            SourceDocumentId = transferRef,
            PaymentId = "out",
            IdempotencyKey = baseIdemKey is not null ? $"{baseIdemKey}:out" : null,
            Direction = FinanceTransactionDirection.Credit,
            Amount = canonicalAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            PaymentMethod = FinancePaymentMethod.BankTransfer,
            FinanceAccountId = sourceAccount.Id,
            BranchId = sourceAccount.BranchId,
            JournalEntryId = journal.Id,
            Category = "Inter-Branch Transfer",
            CounterpartyName = destinationAccount.Name,
            Description = description,
            TransactionDate = transferDate,
            IsAutomated = false,
            CreatedTime = utcNow,
            ModifiedTime = utcNow
        };

        var inTx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = await NextTransactionCodeAsync(tenantId, cancellationToken),
            Status = FinancialTransactionStatus.Completed,
            SourceDocumentType = FinanceSourceDocumentType.BankTransfer,
            SourceDocumentId = transferRef,
            PaymentId = "in",
            IdempotencyKey = baseIdemKey is not null ? $"{baseIdemKey}:in" : null,
            Direction = FinanceTransactionDirection.Debit,
            Amount = canonicalAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            PaymentMethod = FinancePaymentMethod.BankTransfer,
            FinanceAccountId = destinationAccount.Id,
            BranchId = destinationAccount.BranchId,
            JournalEntryId = journal.Id,
            Category = "Inter-Branch Transfer",
            CounterpartyName = sourceAccount.Name,
            Description = description,
            TransactionDate = transferDate,
            IsAutomated = false,
            CreatedTime = utcNow,
            ModifiedTime = utcNow
        };

        ApplyAccountBalanceDelta(sourceAccount, -canonicalAmount, FinanceMoney.CanonicalCurrency);
        ApplyAccountBalanceDelta(destinationAccount, canonicalAmount, FinanceMoney.CanonicalCurrency);

        await _unitOfWork.Finance.AddJournalEntryAsync(journal, cancellationToken);
        await _unitOfWork.Finance.AddTransactionAsync(outTx, cancellationToken);
        await _unitOfWork.Finance.AddTransactionAsync(inTx, cancellationToken);
        await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(cancellationToken);

        return new InterBranchTransferResultDto
        {
            TransferReference = transferRef,
            JournalEntryId = journal.Id,
            JournalNumber = journal.JournalNumber,
            SourceTransactionId = outTx.Id,
            DestinationTransactionId = inTx.Id,
            SourceAccountId = sourceAccount.Id,
            SourceBranchId = sourceAccount.BranchId,
            SourceNewBalance = sourceAccount.CurrentBalance,
            DestinationAccountId = destinationAccount.Id,
            DestinationBranchId = destinationAccount.BranchId,
            DestinationNewBalance = destinationAccount.CurrentBalance,
            Amount = canonicalAmount,
            Currency = FinanceMoney.CanonicalCurrency,
            TransferDate = transferDate,
            Description = description
        };
    }

    // Perpetual Inventory Purchase Posting
    public async Task<InventoryPurchaseResultDto> RecordInventoryPurchaseAsync(RecordInventoryPurchaseDto request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var normalizedCost = FinanceMoney.Normalize(request.TotalCost, request.Currency);
        var canonicalCost = FinanceMoney.ToCanonical(normalizedCost, request.Currency);
        if (canonicalCost <= 0m)
        {
            throw new ArgumentException("Inventory purchase total cost must be greater than zero.");
        }

        var purchaseDate = request.PurchaseDate ?? DateTime.UtcNow;
        var actor = ResolveCurrentUserId();

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            await EnsureAccountingPeriodOpenAsync(tenantId, purchaseDate, ct);

            var branchId = NormalizeOptional(request.BranchId);
            if (request.PaymentMode == InventoryPaymentMode.PaidNow)
            {
                if (string.IsNullOrWhiteSpace(request.FinanceAccountId))
                {
                    throw new ArgumentException("FinanceAccountId is required when inventory PaymentMode is PaidNow.");
                }

                var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.FinanceAccountId.Trim(), tenantId, ct)
                    ?? throw new KeyNotFoundException($"Finance account '{request.FinanceAccountId}' was not found.");
                if (!financeAccount.IsActive)
                {
                    throw new InvalidOperationException($"Finance account '{financeAccount.Name}' is inactive.");
                }

                branchId ??= financeAccount.BranchId;

                var accounts = await _unitOfWork.Finance.ChartOfAccounts
                    .Where(a => a.TenantId == tenantId && (a.Code == InventoryAccountCode || a.Id == financeAccount.LedgerAccountId) && !a.IsDeleted)
                    .ToListAsync(ct);
                var inventoryLedger = accounts.FirstOrDefault(a => a.Code == InventoryAccountCode)
                    ?? throw new InvalidOperationException($"Chart of account '{InventoryAccountCode}' (Inventory) was not found.");
                var cashLedger = accounts.FirstOrDefault(a => a.Id == financeAccount.LedgerAccountId)
                    ?? throw new InvalidOperationException($"Ledger account '{financeAccount.LedgerAccountId}' was not found.");
                if (!inventoryLedger.IsActive || !inventoryLedger.IsPostingAllowed)
                    throw new InvalidOperationException($"Ledger account '{inventoryLedger.Code}' does not allow postings.");
                if (!cashLedger.IsActive || !cashLedger.IsPostingAllowed)
                    throw new InvalidOperationException($"Ledger account '{cashLedger.Code}' does not allow postings.");

                var now = DateTime.UtcNow;
                var description = string.IsNullOrWhiteSpace(request.Notes)
                    ? $"Inventory purchase batch {request.BatchNumber} (PaidNow)"
                    : request.Notes.Trim();

                var journal = new JournalEntry
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    JournalNumber = await NextJournalNumberAsync(tenantId, ct),
                    AccountingDate = purchaseDate,
                    Status = JournalEntryStatus.Posted,
                    SourceDocumentType = FinanceSourceDocumentType.PurchaseOrder,
                    SourceDocumentId = request.InventoryBatchId.ToString(),
                    BranchId = branchId,
                    Description = description,
                    PostedOn = now,
                    PostedBy = actor,
                    CreatedTime = now,
                    ModifiedTime = now
                };

                journal.Lines.Add(new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = inventoryLedger.Id,
                    BranchId = branchId,
                    DebitAmount = canonicalCost,
                    CreditAmount = 0m,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = $"Inventory received ({request.BatchNumber})",
                    CreatedTime = now,
                    ModifiedTime = now
                });
                journal.Lines.Add(new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = cashLedger.Id,
                    BranchId = branchId,
                    DebitAmount = 0m,
                    CreditAmount = canonicalCost,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = $"Cash/Bank paid for batch {request.BatchNumber}",
                    CreatedTime = now,
                    ModifiedTime = now
                });

                var tx = new FinancialTransaction
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    Code = await NextTransactionCodeAsync(tenantId, ct),
                    Status = FinancialTransactionStatus.Completed,
                    SourceDocumentType = FinanceSourceDocumentType.PurchaseOrder,
                    SourceDocumentId = request.InventoryBatchId.ToString(),
                    IdempotencyKey = request.InventoryBatchId > 0 ? $"inv-purchase:{request.InventoryBatchId}" : null,
                    Direction = FinanceTransactionDirection.Credit,
                    Amount = canonicalCost,
                    Currency = FinanceMoney.CanonicalCurrency,
                    PaymentMethod = financeAccount.Type == FinanceAccountType.Cash ? FinancePaymentMethod.Cash : FinancePaymentMethod.BankTransfer,
                    FinanceAccountId = financeAccount.Id,
                    BranchId = branchId,
                    JournalEntryId = journal.Id,
                    Category = "Inventory Purchase",
                    Description = description,
                    TransactionDate = purchaseDate,
                    IsAutomated = true,
                    CreatedTime = now,
                    ModifiedTime = now
                };

                ApplyAccountBalanceDelta(financeAccount, -canonicalCost, FinanceMoney.CanonicalCurrency);
                await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
                await _unitOfWork.Finance.AddTransactionAsync(tx, ct);
                await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

                return new InventoryPurchaseResultDto
                {
                    JournalEntryId = journal.Id,
                    JournalNumber = journal.JournalNumber,
                    TransactionId = tx.Id,
                    Amount = canonicalCost,
                    Currency = FinanceMoney.CanonicalCurrency
                };
            }
            else
            {
                if (!request.SupplierId.HasValue || request.SupplierId.Value <= 0)
                {
                    throw new ArgumentException("SupplierId is required when inventory PaymentMode is SupplierCredit.");
                }

                var accounts = await _unitOfWork.Finance.ChartOfAccounts
                    .Where(a => a.TenantId == tenantId && (a.Code == InventoryAccountCode || a.Code == AccountsPayableAccountCode) && !a.IsDeleted)
                    .ToDictionaryAsync(a => a.Code, StringComparer.Ordinal, ct);
                if (!accounts.TryGetValue(InventoryAccountCode, out var inventoryLedger) || !inventoryLedger.IsActive || !inventoryLedger.IsPostingAllowed)
                    throw new InvalidOperationException($"Chart of account '{InventoryAccountCode}' (Inventory) is missing or does not allow postings.");
                if (!accounts.TryGetValue(AccountsPayableAccountCode, out var apLedger) || !apLedger.IsActive || !apLedger.IsPostingAllowed)
                    throw new InvalidOperationException($"Chart of account '{AccountsPayableAccountCode}' (Accounts Payable) is missing or does not allow postings.");

                var now = DateTime.UtcNow;
                var invoiceNumber = NormalizeOptional(request.InvoiceNumber) ?? request.BatchNumber;
                var description = string.IsNullOrWhiteSpace(request.Notes)
                    ? $"Inventory purchase batch {request.BatchNumber} (SupplierCredit)"
                    : request.Notes.Trim();

                var journal = new JournalEntry
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    JournalNumber = await NextJournalNumberAsync(tenantId, ct),
                    AccountingDate = purchaseDate,
                    Status = JournalEntryStatus.Posted,
                    SourceDocumentType = FinanceSourceDocumentType.SupplierInvoice,
                    SourceDocumentId = request.InventoryBatchId.ToString(),
                    BranchId = branchId,
                    Description = description,
                    PostedOn = now,
                    PostedBy = actor,
                    CreatedTime = now,
                    ModifiedTime = now
                };

                journal.Lines.Add(new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = inventoryLedger.Id,
                    BranchId = branchId,
                    DebitAmount = canonicalCost,
                    CreditAmount = 0m,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = $"Inventory received ({request.BatchNumber})",
                    CreatedTime = now,
                    ModifiedTime = now
                });
                journal.Lines.Add(new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = apLedger.Id,
                    BranchId = branchId,
                    DebitAmount = 0m,
                    CreditAmount = canonicalCost,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = $"Supplier payable ({invoiceNumber})",
                    CreatedTime = now,
                    ModifiedTime = now
                });

                var status = request.DueDate.HasValue && request.DueDate.Value < now
                    ? SupplierPayableStatus.Overdue
                    : SupplierPayableStatus.Open;

                var payable = new SupplierPayable
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    BranchId = branchId,
                    SupplierId = request.SupplierId.Value,
                    InventoryBatchId = request.InventoryBatchId > 0 ? request.InventoryBatchId : null,
                    InvoiceNumber = invoiceNumber,
                    JournalEntryId = journal.Id,
                    OriginalAmount = canonicalCost,
                    PaidAmount = 0m,
                    RemainingAmount = canonicalCost,
                    DueDate = request.DueDate,
                    Status = status,
                    Notes = NormalizeOptional(request.Notes),
                    CreatedTime = now,
                    ModifiedTime = now
                };

                await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
                await _unitOfWork.Finance.AddSupplierPayableAsync(payable, ct);
                await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

                return new InventoryPurchaseResultDto
                {
                    JournalEntryId = journal.Id,
                    JournalNumber = journal.JournalNumber,
                    SupplierPayableId = payable.Id,
                    Amount = canonicalCost,
                    Currency = FinanceMoney.CanonicalCurrency
                };
            }
        }, cancellationToken);
    }

    // Customer Receivables (AR 1200)
    public async Task<IReadOnlyList<CustomerReceivableDto>> RecordCustomerCreditsAsync(IEnumerable<RecordCustomerCreditDto> requests, CancellationToken cancellationToken = default)
    {
        var requestList = requests?.ToList() ?? new List<RecordCustomerCreditDto>();
        if (requestList.Count == 0) return Array.Empty<CustomerReceivableDto>();

        foreach (var tenantId in requestList.Select(r => string.IsNullOrWhiteSpace(r.TenantId) ? FinanceDefaults.TenantId : r.TenantId.Trim()).Distinct(StringComparer.Ordinal))
        {
            await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);
        }

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var results = new List<CustomerReceivableDto>(requestList.Count);
            var ordersDict = new Dictionary<string, Order>(StringComparer.Ordinal);
            var existingTotalByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var batchCreditByKey = new Dictionary<(string TenantId, string OrderId), decimal>();
            var batchSplitTotals = new Dictionary<(string TenantId, string OrderId), (decimal Revenue, decimal Shipping, decimal Tax)>();
            var createdAny = false;

            foreach (var orderId in requestList.Select(r => r.OrderId).Distinct(StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException("Order id is required.");
                var order = await _unitOfWork.Orders.GetOrderWithItemsAsync(orderId)
                    ?? throw new KeyNotFoundException($"Order {orderId} was not found.");
                if (order.IsDeleted) throw new KeyNotFoundException($"Order {orderId} was not found.");
                ordersDict[orderId] = order;
            }

            var actor = ResolveCurrentUserId();
            var now = DateTime.UtcNow;

            foreach (var request in requestList)
            {
                var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
                var order = ordersDict[request.OrderId];
                var paymentId = NormalizeOptional(request.PaymentId);

                if (paymentId is not null)
                {
                    var existingAr = await _unitOfWork.Finance.CustomerReceivables
                        .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.OrderId == order.Id && r.PaymentId == paymentId && !r.IsDeleted, ct);
                    if (existingAr is not null)
                    {
                        results.Add(ToCustomerReceivableDto(existingAr, null));
                        continue;
                    }
                }

                var canonicalAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount, request.Currency), request.Currency);
                if (canonicalAmount <= 0m) throw new ArgumentException($"Credit amount for order '{order.Id}' must be greater than zero.");

                var orderFinalAmount = FinanceMoney.Normalize(order.FinalAmount, FinanceMoney.CanonicalCurrency);
                if (orderFinalAmount <= 0m) throw new InvalidOperationException("Cannot record credit for a zero or negative order total.");

                var orderKey = (tenantId, order.Id);
                if (!existingTotalByKey.TryGetValue(orderKey, out var existingTotal))
                {
                    var existingTxPaid = await _unitOfWork.Finance.FinancialTransactions
                        .Where(x => x.TenantId == tenantId
                                    && x.SourceDocumentType == FinanceSourceDocumentType.SalesOrder
                                    && x.SourceDocumentId == order.Id
                                    && x.Status == FinancialTransactionStatus.Completed
                                    && !x.IsDeleted)
                        .SumAsync(x => x.Amount, ct);
                    var existingArPaid = await _unitOfWork.Finance.CustomerReceivables
                        .Where(x => x.TenantId == tenantId && x.OrderId == order.Id && !x.IsDeleted)
                        .SumAsync(x => x.OriginalAmount, ct);
                    existingTotal = existingTxPaid + existingArPaid;
                    existingTotalByKey[orderKey] = existingTotal;
                }

                var newBatchTotal = batchCreditByKey.GetValueOrDefault(orderKey) + canonicalAmount;
                if (existingTotal + newBatchTotal > orderFinalAmount)
                {
                    throw new InvalidOperationException(
                        $"Total completed payments and credit ({existingTotal + newBatchTotal}) for order '{order.Id}' would exceed order final amount ({orderFinalAmount}).");
                }
                batchCreditByKey[orderKey] = newBatchTotal;

                var accountingDate = request.AccountingDate ?? order.CreatedTime;
                await EnsureAccountingPeriodOpenAsync(tenantId, accountingDate, ct);

                var branchId = NormalizeOptional(request.BranchId) ?? order.BranchId;
                var arLedger = await _unitOfWork.Finance.ChartOfAccounts
                    .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Code == AccountsReceivableAccountCode && !a.IsDeleted, ct)
                    ?? throw new InvalidOperationException($"Chart of account '{AccountsReceivableAccountCode}' (Accounts Receivable) was not found.");
                if (!arLedger.IsActive || !arLedger.IsPostingAllowed)
                    throw new InvalidOperationException($"Chart of account '{AccountsReceivableAccountCode}' does not allow postings.");

                var split = await ComputeOrderRevenueSplitAsync(tenantId, order, canonicalAmount, batchSplitTotals, ct);

                var journal = new JournalEntry
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    JournalNumber = await NextJournalNumberAsync(tenantId, ct),
                    AccountingDate = accountingDate,
                    Status = JournalEntryStatus.Posted,
                    SourceDocumentType = FinanceSourceDocumentType.SalesOrder,
                    SourceDocumentId = order.Id,
                    BranchId = branchId,
                    Description = string.IsNullOrWhiteSpace(request.Notes) ? $"Customer credit sale for order {order.Id}" : request.Notes.Trim(),
                    PostedOn = now,
                    PostedBy = actor,
                    CreatedTime = now,
                    ModifiedTime = now
                };

                journal.Lines.Add(new JournalEntryLine
                {
                    Id = Guid.NewGuid().ToString(),
                    JournalEntryId = journal.Id,
                    LedgerAccountId = arLedger.Id,
                    BranchId = branchId,
                    DebitAmount = canonicalAmount,
                    CreditAmount = 0m,
                    Currency = FinanceMoney.CanonicalCurrency,
                    ExchangeRateToBase = 1m,
                    Description = $"Accounts Receivable for order {order.Id}",
                    CreatedTime = now,
                    ModifiedTime = now
                });

                await AppendSalesRevenueSplitCreditLinesAsync(journal, tenantId, branchId, split, order.Id, now, ct);

                var customerId = !string.IsNullOrWhiteSpace(request.CustomerId) ? request.CustomerId.Trim() : order.CustomerId;
                var receivable = new CustomerReceivable
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    BranchId = branchId,
                    CustomerId = customerId,
                    OrderId = order.Id,
                    PaymentId = paymentId,
                    JournalEntryId = journal.Id,
                    OriginalAmount = canonicalAmount,
                    PaidAmount = 0m,
                    RemainingAmount = canonicalAmount,
                    DueDate = request.DueDate,
                    Status = request.DueDate.HasValue && request.DueDate.Value < now
                        ? CustomerReceivableStatus.Overdue
                        : CustomerReceivableStatus.Open,
                    Notes = NormalizeOptional(request.Notes),
                    CreatedTime = now,
                    ModifiedTime = now
                };

                await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
                await _unitOfWork.Finance.AddCustomerReceivableAsync(receivable, ct);
                results.Add(ToCustomerReceivableDto(receivable, null));
                createdAny = true;
            }

            if (createdAny)
            {
                await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);
            }

            return results;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<CustomerReceivableDto>> GetReceivablesAsync(
        string tenantId = FinanceDefaults.TenantId,
        string? branchId = null,
        string? customerId = null,
        CustomerReceivableStatus? status = null,
        bool overdueOnly = false,
        CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var now = DateTime.UtcNow;

        var q = _unitOfWork.Finance.CustomerReceivables
            .Include(r => r.Customer)
            .Where(r => r.TenantId == normalizedTenantId && !r.IsDeleted);

        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all") q = q.Where(r => r.BranchId == branchId);
        if (!string.IsNullOrWhiteSpace(customerId)) q = q.Where(r => r.CustomerId == customerId);
        if (overdueOnly)
        {
            q = q.Where(r => r.Status != CustomerReceivableStatus.Settled && r.RemainingAmount > 0m && r.DueDate.HasValue && r.DueDate.Value < now);
        }
        else if (status.HasValue)
        {
            if (status.Value == CustomerReceivableStatus.Overdue)
            {
                q = q.Where(r => r.Status == CustomerReceivableStatus.Overdue
                                 || (r.Status != CustomerReceivableStatus.Settled && r.RemainingAmount > 0m && r.DueDate.HasValue && r.DueDate.Value < now));
            }
            else
            {
                q = q.Where(r => r.Status == status.Value);
            }
        }

        var list = await q.OrderBy(r => r.DueDate ?? DateTime.MaxValue).ThenByDescending(r => r.CreatedTime).ToListAsync(cancellationToken);
        return list.Select(r => ToCustomerReceivableDto(
            r,
            r.Customer is null ? null : $"{r.Customer.FirstName} {r.Customer.LastName}".Trim())).ToList();
    }

    public async Task<SettleReceivableResultDto> SettleReceivableAsync(string id, SettleReceivableDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Receivable ID is required.");
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.FinanceAccountId)) throw new ArgumentException("Finance account ID is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var canonicalAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount, request.Currency), request.Currency);
        if (canonicalAmount <= 0m) throw new ArgumentException("Settlement amount must be greater than zero.");

        var settlementDate = request.SettlementDate ?? DateTime.UtcNow;
        var actor = ResolveCurrentUserId();

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var receivable = await _unitOfWork.Finance.GetCustomerReceivableForUpdateAsync(id.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Customer receivable '{id}' was not found.");
            if (receivable.Status == CustomerReceivableStatus.Settled || receivable.RemainingAmount <= 0m)
            {
                throw new InvalidOperationException("Customer receivable is already settled.");
            }
            if (canonicalAmount > receivable.RemainingAmount)
            {
                throw new InvalidOperationException($"Settlement amount ({canonicalAmount}) exceeds remaining receivable balance ({receivable.RemainingAmount}).");
            }

            await EnsureAccountingPeriodOpenAsync(tenantId, settlementDate, ct);

            var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.FinanceAccountId.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Finance account '{request.FinanceAccountId}' was not found.");
            if (!financeAccount.IsActive) throw new InvalidOperationException($"Finance account '{financeAccount.Name}' is inactive.");

            var cashLedger = await _unitOfWork.Finance.ChartOfAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Id == financeAccount.LedgerAccountId && !a.IsDeleted, ct)
                ?? throw new KeyNotFoundException($"Ledger account '{financeAccount.LedgerAccountId}' was not found.");
            var arLedger = await _unitOfWork.Finance.ChartOfAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Code == AccountsReceivableAccountCode && !a.IsDeleted, ct)
                ?? throw new InvalidOperationException($"Chart of account '{AccountsReceivableAccountCode}' (Accounts Receivable) was not found.");

            var now = DateTime.UtcNow;
            var branchId = receivable.BranchId ?? financeAccount.BranchId;
            var description = string.IsNullOrWhiteSpace(request.Note)
                ? $"AR settlement for order {receivable.OrderId}"
                : request.Note.Trim();

            var journal = new JournalEntry
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                JournalNumber = await NextJournalNumberAsync(tenantId, ct),
                AccountingDate = settlementDate,
                Status = JournalEntryStatus.Posted,
                SourceDocumentType = FinanceSourceDocumentType.ManualJournal,
                SourceDocumentId = receivable.Id,
                BranchId = branchId,
                Description = description,
                PostedOn = now,
                PostedBy = actor,
                CreatedTime = now,
                ModifiedTime = now
            };

            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = cashLedger.Id,
                BranchId = branchId,
                DebitAmount = canonicalAmount,
                CreditAmount = 0m,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = description,
                CreatedTime = now,
                ModifiedTime = now
            });
            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = arLedger.Id,
                BranchId = branchId,
                DebitAmount = 0m,
                CreditAmount = canonicalAmount,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = $"AR reduced for order {receivable.OrderId}",
                CreatedTime = now,
                ModifiedTime = now
            });

            var tx = new FinancialTransaction
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                Code = await NextTransactionCodeAsync(tenantId, ct),
                Status = FinancialTransactionStatus.Completed,
                SourceDocumentType = FinanceSourceDocumentType.ManualJournal,
                SourceDocumentId = receivable.Id,
                IdempotencyKey = NormalizeOptional(request.IdempotencyKey),
                Direction = FinanceTransactionDirection.Debit,
                Amount = canonicalAmount,
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentMethod = request.PaymentMethod,
                FinanceAccountId = financeAccount.Id,
                BranchId = branchId,
                JournalEntryId = journal.Id,
                Category = ArSettlementCategory,
                CounterpartyId = receivable.CustomerId,
                Description = description,
                TransactionDate = settlementDate,
                IsAutomated = false,
                CreatedTime = now,
                ModifiedTime = now
            };

            ApplyAccountBalanceDelta(financeAccount, canonicalAmount, FinanceMoney.CanonicalCurrency);

            receivable.PaidAmount = FinanceMoney.Normalize(receivable.PaidAmount + canonicalAmount, FinanceMoney.CanonicalCurrency);
            receivable.RemainingAmount = Math.Max(0m, receivable.OriginalAmount - receivable.PaidAmount);
            receivable.Status = receivable.RemainingAmount == 0m
                ? CustomerReceivableStatus.Settled
                : (receivable.DueDate.HasValue && receivable.DueDate.Value < now
                    ? CustomerReceivableStatus.Overdue
                    : CustomerReceivableStatus.PartiallyPaid);
            receivable.ModifiedTime = now;

            await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
            await _unitOfWork.Finance.AddTransactionAsync(tx, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

            return new SettleReceivableResultDto
            {
                Receivable = ToCustomerReceivableDto(receivable, null),
                Transaction = ToTransactionDto(tx)
            };
        }, cancellationToken);
    }

    // Supplier Payables (AP 2100)
    public async Task<IReadOnlyList<SupplierPayableDto>> GetPayablesAsync(
        string tenantId = FinanceDefaults.TenantId,
        string? branchId = null,
        int? supplierId = null,
        SupplierPayableStatus? status = null,
        bool overdueOnly = false,
        CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var now = DateTime.UtcNow;

        var q = _unitOfWork.Finance.SupplierPayables
            .Include(p => p.Supplier)
            .Where(p => p.TenantId == normalizedTenantId && !p.IsDeleted);

        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all") q = q.Where(p => p.BranchId == branchId);
        if (supplierId.HasValue) q = q.Where(p => p.SupplierId == supplierId.Value);
        if (overdueOnly)
        {
            q = q.Where(p => p.Status != SupplierPayableStatus.Settled && p.RemainingAmount > 0m && p.DueDate.HasValue && p.DueDate.Value < now);
        }
        else if (status.HasValue)
        {
            if (status.Value == SupplierPayableStatus.Overdue)
            {
                q = q.Where(p => p.Status == SupplierPayableStatus.Overdue
                                 || (p.Status != SupplierPayableStatus.Settled && p.RemainingAmount > 0m && p.DueDate.HasValue && p.DueDate.Value < now));
            }
            else
            {
                q = q.Where(p => p.Status == status.Value);
            }
        }

        var list = await q.OrderBy(p => p.DueDate ?? DateTime.MaxValue).ThenByDescending(p => p.CreatedTime).ToListAsync(cancellationToken);
        return list.Select(p => ToSupplierPayableDto(p, p.Supplier?.Name)).ToList();
    }

    public async Task<PaySupplierPayableResultDto> PaySupplierPayableAsync(string id, PaySupplierPayableDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Payable ID is required.");
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.FinanceAccountId)) throw new ArgumentException("Finance account ID is required.");

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId.Trim();
        await EnsureDefaultsForTenantAsync(tenantId, cancellationToken);

        var canonicalAmount = FinanceMoney.ToCanonical(FinanceMoney.Normalize(request.Amount, request.Currency), request.Currency);
        if (canonicalAmount <= 0m) throw new ArgumentException("Payment amount must be greater than zero.");

        var paymentDate = request.PaymentDate ?? DateTime.UtcNow;
        var actor = ResolveCurrentUserId();

        return await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var payable = await _unitOfWork.Finance.GetSupplierPayableForUpdateAsync(id.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Supplier payable '{id}' was not found.");
            if (payable.Status == SupplierPayableStatus.Settled || payable.RemainingAmount <= 0m)
            {
                throw new InvalidOperationException("Supplier payable is already settled.");
            }
            if (canonicalAmount > payable.RemainingAmount)
            {
                throw new InvalidOperationException($"Payment amount ({canonicalAmount}) exceeds remaining payable balance ({payable.RemainingAmount}).");
            }

            await EnsureAccountingPeriodOpenAsync(tenantId, paymentDate, ct);

            var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.FinanceAccountId.Trim(), tenantId, ct)
                ?? throw new KeyNotFoundException($"Finance account '{request.FinanceAccountId}' was not found.");
            if (!financeAccount.IsActive) throw new InvalidOperationException($"Finance account '{financeAccount.Name}' is inactive.");

            var cashLedger = await _unitOfWork.Finance.ChartOfAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Id == financeAccount.LedgerAccountId && !a.IsDeleted, ct)
                ?? throw new KeyNotFoundException($"Ledger account '{financeAccount.LedgerAccountId}' was not found.");
            var apLedger = await _unitOfWork.Finance.ChartOfAccounts
                .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.Code == AccountsPayableAccountCode && !a.IsDeleted, ct)
                ?? throw new InvalidOperationException($"Chart of account '{AccountsPayableAccountCode}' (Accounts Payable) was not found.");

            var now = DateTime.UtcNow;
            var branchId = payable.BranchId ?? financeAccount.BranchId;
            var description = string.IsNullOrWhiteSpace(request.Note)
                ? $"AP settlement for supplier invoice {payable.InvoiceNumber ?? payable.Id}"
                : request.Note.Trim();

            var journal = new JournalEntry
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                JournalNumber = await NextJournalNumberAsync(tenantId, ct),
                AccountingDate = paymentDate,
                Status = JournalEntryStatus.Posted,
                SourceDocumentType = FinanceSourceDocumentType.SupplierInvoice,
                SourceDocumentId = payable.Id,
                BranchId = branchId,
                Description = description,
                PostedOn = now,
                PostedBy = actor,
                CreatedTime = now,
                ModifiedTime = now
            };

            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = apLedger.Id,
                BranchId = branchId,
                DebitAmount = canonicalAmount,
                CreditAmount = 0m,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = $"AP reduced ({payable.InvoiceNumber ?? payable.Id})",
                CreatedTime = now,
                ModifiedTime = now
            });
            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = cashLedger.Id,
                BranchId = branchId,
                DebitAmount = 0m,
                CreditAmount = canonicalAmount,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = description,
                CreatedTime = now,
                ModifiedTime = now
            });

            var tx = new FinancialTransaction
            {
                Id = Guid.NewGuid().ToString(),
                TenantId = tenantId,
                Code = await NextTransactionCodeAsync(tenantId, ct),
                Status = FinancialTransactionStatus.Completed,
                SourceDocumentType = FinanceSourceDocumentType.SupplierInvoice,
                SourceDocumentId = payable.Id,
                IdempotencyKey = NormalizeOptional(request.IdempotencyKey),
                Direction = FinanceTransactionDirection.Credit,
                Amount = canonicalAmount,
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentMethod = request.PaymentMethod,
                FinanceAccountId = financeAccount.Id,
                BranchId = branchId,
                JournalEntryId = journal.Id,
                Category = ApSettlementCategory,
                CounterpartyId = payable.SupplierId.ToString(),
                Description = description,
                TransactionDate = paymentDate,
                IsAutomated = false,
                CreatedTime = now,
                ModifiedTime = now
            };

            ApplyAccountBalanceDelta(financeAccount, -canonicalAmount, FinanceMoney.CanonicalCurrency);

            payable.PaidAmount = FinanceMoney.Normalize(payable.PaidAmount + canonicalAmount, FinanceMoney.CanonicalCurrency);
            payable.RemainingAmount = Math.Max(0m, payable.OriginalAmount - payable.PaidAmount);
            payable.Status = payable.RemainingAmount == 0m
                ? SupplierPayableStatus.Settled
                : (payable.DueDate.HasValue && payable.DueDate.Value < now
                    ? SupplierPayableStatus.Overdue
                    : SupplierPayableStatus.PartiallyPaid);
            payable.ModifiedTime = now;

            await _unitOfWork.Finance.AddJournalEntryAsync(journal, ct);
            await _unitOfWork.Finance.AddTransactionAsync(tx, ct);
            await _unitOfWork.Finance.SaveChangesWithAccountBalanceRetryAsync(ct);

            return new PaySupplierPayableResultDto
            {
                Payable = ToSupplierPayableDto(payable, null),
                Transaction = ToTransactionDto(tx)
            };
        }, cancellationToken);
    }

    // Financial Statements (GL-backed)
    public async Task<IncomeStatementDto> GetIncomeStatementAsync(
        string tenantId = FinanceDefaults.TenantId,
        string? branchId = null,
        DateTime? from = null,
        DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var normalizedBranchId = string.IsNullOrWhiteSpace(branchId) || branchId == "all" ? null : branchId.Trim();
        var normalizedFrom = from.HasValue ? NormalizePeriodStart(from.Value) : (DateTime?)null;
        var normalizedTo = to.HasValue ? NormalizePeriodEnd(to.Value) : (DateTime?)null;

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == normalizedTenantId && !a.IsDeleted)
            .OrderBy(a => a.Code)
            .ToListAsync(cancellationToken);

        var lineAggs = await _unitOfWork.Finance.JournalEntryLines
            .Where(l => !l.IsDeleted
                        && (normalizedBranchId == null || l.BranchId == normalizedBranchId)
                        && _unitOfWork.Finance.JournalEntries.Any(j =>
                            j.Id == l.JournalEntryId
                            && j.TenantId == normalizedTenantId
                            && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                            && !j.IsDeleted
                            && (normalizedBranchId == null || j.BranchId == normalizedBranchId || l.BranchId == normalizedBranchId)
                            && (normalizedFrom == null || j.AccountingDate >= normalizedFrom.Value)
                            && (normalizedTo == null || j.AccountingDate <= normalizedTo.Value)))
            .GroupBy(l => l.LedgerAccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                TotalDebit = g.Sum(x => x.DebitAmount),
                TotalCredit = g.Sum(x => x.CreditAmount)
            })
            .ToDictionaryAsync(x => x.AccountId, cancellationToken);

        decimal grossSales = 0m, salesReturns = 0m, shippingRevenue = 0m, cogs = 0m;
        var operatingExpenses = new List<OperatingExpenseLineDto>();

        foreach (var account in accounts)
        {
            if (!lineAggs.TryGetValue(account.Id, out var agg)) continue;

            if (account.Code == ShippingRevenueAccountCode)
            {
                shippingRevenue += agg.TotalCredit - agg.TotalDebit;
            }
            else if (account.Type == LedgerAccountType.Revenue)
            {
                grossSales += agg.TotalCredit - agg.TotalDebit;
            }
            else if (account.Type == LedgerAccountType.ContraRevenue)
            {
                salesReturns += agg.TotalDebit - agg.TotalCredit;
            }
            else if (account.Code == CogsAccountCode)
            {
                cogs += agg.TotalDebit - agg.TotalCredit;
            }
            else if (account.Type == LedgerAccountType.Expense)
            {
                var amount = agg.TotalDebit - agg.TotalCredit;
                if (amount != 0m)
                {
                    operatingExpenses.Add(new OperatingExpenseLineDto
                    {
                        AccountCode = account.Code,
                        AccountName = account.Name,
                        Amount = amount
                    });
                }
            }
        }

        var netSales = grossSales - salesReturns;
        var totalTopLine = netSales + shippingRevenue;
        var grossProfit = totalTopLine - cogs;
        var grossMarginPercent = totalTopLine > 0m
            ? Math.Round((grossProfit / totalTopLine) * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;
        var totalOpEx = operatingExpenses.Sum(e => e.Amount);
        var netProfit = grossProfit - totalOpEx;

        return new IncomeStatementDto
        {
            TenantId = normalizedTenantId,
            BranchId = normalizedBranchId,
            From = normalizedFrom,
            To = normalizedTo,
            Currency = FinanceMoney.CanonicalCurrency,
            GrossSales = grossSales,
            SalesReturns = salesReturns,
            NetSales = netSales,
            ShippingRevenue = shippingRevenue,
            COGS = cogs,
            GrossProfit = grossProfit,
            GrossMarginPercent = grossMarginPercent,
            OperatingExpenses = operatingExpenses,
            TotalOperatingExpenses = totalOpEx,
            NetProfit = netProfit
        };
    }

    public async Task<BalanceSheetDto> GetBalanceSheetAsync(
        string tenantId = FinanceDefaults.TenantId,
        string? branchId = null,
        DateTime? asOf = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? FinanceDefaults.TenantId : tenantId.Trim();
        var normalizedBranchId = string.IsNullOrWhiteSpace(branchId) || branchId == "all" ? null : branchId.Trim();
        var normalizedAsOf = asOf.HasValue ? NormalizePeriodEnd(asOf.Value) : (DateTime?)null;

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == normalizedTenantId && !a.IsDeleted)
            .OrderBy(a => a.Code)
            .ToListAsync(cancellationToken);

        var lineAggs = await _unitOfWork.Finance.JournalEntryLines
            .Where(l => !l.IsDeleted
                        && (normalizedBranchId == null || l.BranchId == normalizedBranchId)
                        && _unitOfWork.Finance.JournalEntries.Any(j =>
                            j.Id == l.JournalEntryId
                            && j.TenantId == normalizedTenantId
                            && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                            && !j.IsDeleted
                            && (normalizedBranchId == null || j.BranchId == normalizedBranchId || l.BranchId == normalizedBranchId)
                            && (normalizedAsOf == null || j.AccountingDate <= normalizedAsOf.Value)))
            .GroupBy(l => l.LedgerAccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                TotalDebit = g.Sum(x => x.DebitAmount),
                TotalCredit = g.Sum(x => x.CreditAmount)
            })
            .ToDictionaryAsync(x => x.AccountId, cancellationToken);

        var assets = new List<BalanceSheetLineDto>();
        var liabilities = new List<BalanceSheetLineDto>();
        var equity = new List<BalanceSheetLineDto>();
        decimal currentEarnings = 0m;

        foreach (var account in accounts)
        {
            if (!lineAggs.TryGetValue(account.Id, out var agg)) continue;

            switch (account.Type)
            {
                case LedgerAccountType.Asset:
                case LedgerAccountType.ContraAsset:
                    var assetBalance = agg.TotalDebit - agg.TotalCredit;
                    if (assetBalance != 0m)
                        assets.Add(new BalanceSheetLineDto { AccountCode = account.Code, AccountName = account.Name, Balance = assetBalance });
                    break;
                case LedgerAccountType.Liability:
                    var liabBalance = agg.TotalCredit - agg.TotalDebit;
                    if (liabBalance != 0m)
                        liabilities.Add(new BalanceSheetLineDto { AccountCode = account.Code, AccountName = account.Name, Balance = liabBalance });
                    break;
                case LedgerAccountType.Equity:
                    var eqBalance = agg.TotalCredit - agg.TotalDebit;
                    if (eqBalance != 0m)
                        equity.Add(new BalanceSheetLineDto { AccountCode = account.Code, AccountName = account.Name, Balance = eqBalance });
                    break;
                case LedgerAccountType.Revenue:
                case LedgerAccountType.ContraRevenue:
                    currentEarnings += agg.TotalCredit - agg.TotalDebit;
                    break;
                case LedgerAccountType.Expense:
                    currentEarnings -= agg.TotalDebit - agg.TotalCredit;
                    break;
            }
        }

        if (currentEarnings != 0m)
        {
            equity.Add(new BalanceSheetLineDto
            {
                AccountCode = "3999",
                AccountName = "Retained Earnings (Current Period)",
                Balance = currentEarnings
            });
        }

        var totalAssets = assets.Sum(a => a.Balance);
        var totalLiabilities = liabilities.Sum(l => l.Balance);
        var totalEquity = equity.Sum(e => e.Balance);
        var totalLiabilitiesAndEquity = totalLiabilities + totalEquity;

        return new BalanceSheetDto
        {
            TenantId = normalizedTenantId,
            BranchId = normalizedBranchId,
            AsOf = normalizedAsOf,
            Currency = FinanceMoney.CanonicalCurrency,
            Assets = assets,
            Liabilities = liabilities,
            Equity = equity,
            TotalAssets = totalAssets,
            TotalLiabilities = totalLiabilities,
            TotalEquity = totalEquity,
            TotalLiabilitiesAndEquity = totalLiabilitiesAndEquity,
            IsBalanced = totalAssets == totalLiabilitiesAndEquity
        };
    }

    private async Task<(decimal Revenue, decimal Shipping, decimal Tax)> ComputeOrderRevenueSplitAsync(
        string tenantId,
        Order order,
        decimal amount,
        Dictionary<(string TenantId, string OrderId), (decimal Revenue, decimal Shipping, decimal Tax)> batchTotals,
        CancellationToken cancellationToken)
    {
        var netSubtotal = FinanceMoney.Normalize(order.NetSubtotal, FinanceMoney.CanonicalCurrency);
        var shipping = FinanceMoney.Normalize(order.ShippingAmount, FinanceMoney.CanonicalCurrency);
        var tax = FinanceMoney.Normalize(order.TaxAmount, FinanceMoney.CanonicalCurrency);
        var orderFinal = netSubtotal + shipping + tax;

        if (shipping <= 0m && tax <= 0m)
        {
            return (amount, 0m, 0m);
        }

        var codes = new[] { RevenueAccountCode, ShippingRevenueAccountCode, VatPayableAccountCode };
        var codeMap = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == tenantId && codes.Contains(a.Code) && !a.IsDeleted)
            .ToDictionaryAsync(a => a.Id, a => a.Code, StringComparer.Ordinal, cancellationToken);
        var ledgerIds = codeMap.Keys.ToList();

        var existingLines = await _unitOfWork.Finance.JournalEntryLines
            .Where(l => !l.IsDeleted
                        && ledgerIds.Contains(l.LedgerAccountId)
                        && _unitOfWork.Finance.JournalEntries.Any(j =>
                            j.Id == l.JournalEntryId
                            && j.TenantId == tenantId
                            && j.SourceDocumentType == FinanceSourceDocumentType.SalesOrder
                            && j.SourceDocumentId == order.Id
                            && (j.Status == JournalEntryStatus.Posted || j.Status == JournalEntryStatus.Reversed)
                            && !j.IsDeleted))
            .Select(l => new { l.LedgerAccountId, NetCredit = l.CreditAmount - l.DebitAmount })
            .ToListAsync(cancellationToken);

        decimal postedRev = 0m, postedShip = 0m, postedTax = 0m;
        foreach (var line in existingLines)
        {
            var code = codeMap[line.LedgerAccountId];
            if (code == RevenueAccountCode) postedRev += line.NetCredit;
            else if (code == ShippingRevenueAccountCode) postedShip += line.NetCredit;
            else if (code == VatPayableAccountCode) postedTax += line.NetCredit;
        }

        var orderKey = (tenantId, order.Id);
        if (batchTotals.TryGetValue(orderKey, out var b))
        {
            postedRev += b.Revenue;
            postedShip += b.Shipping;
            postedTax += b.Tax;
        }

        var remRev = Math.Max(0m, netSubtotal - postedRev);
        var remShip = Math.Max(0m, shipping - postedShip);
        var remTax = Math.Max(0m, tax - postedTax);
        var remTotal = remRev + remShip + remTax;

        decimal revShare, shipShare, taxShare;
        if (amount >= remTotal)
        {
            revShare = remRev;
            shipShare = remShip;
            taxShare = remTax;
        }
        else
        {
            shipShare = orderFinal > 0m
                ? FinanceMoney.Normalize(Math.Min(remShip, amount * (shipping / orderFinal)), FinanceMoney.CanonicalCurrency)
                : 0m;
            taxShare = orderFinal > 0m
                ? FinanceMoney.Normalize(Math.Min(remTax, amount * (tax / orderFinal)), FinanceMoney.CanonicalCurrency)
                : 0m;
            revShare = amount - shipShare - taxShare;
            if (revShare > remRev)
            {
                var overflow = revShare - remRev;
                revShare = remRev;
                var addShip = Math.Min(remShip - shipShare, overflow);
                shipShare += addShip;
                taxShare += overflow - addShip;
            }
            else if (revShare < 0m)
            {
                var deficit = -revShare;
                revShare = 0m;
                var subShip = Math.Min(shipShare, deficit);
                shipShare -= subShip;
                taxShare -= deficit - subShip;
            }
        }

        batchTotals[orderKey] = (b.Revenue + revShare, b.Shipping + shipShare, b.Tax + taxShare);
        return (revShare, shipShare, taxShare);
    }

    private async Task PostSalesOrderTransactionWithSplitAsync(
        FinancialTransaction tx,
        (decimal Revenue, decimal Shipping, decimal Tax) split,
        string actor,
        CancellationToken cancellationToken)
    {
        await EnsureAccountingPeriodOpenAsync(tx.TenantId, tx.TransactionDate, cancellationToken);

        var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(tx.FinanceAccountId, tx.TenantId, cancellationToken)
            ?? throw new KeyNotFoundException($"Finance account {tx.FinanceAccountId} was not found.");
        if (financeAccount.Currency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            throw new InvalidOperationException($"Finance account '{financeAccount.Name}' currency '{financeAccount.Currency}' requires an explicit exchange rate.");
        }
        if (string.IsNullOrWhiteSpace(tx.BranchId))
        {
            tx.BranchId = financeAccount.BranchId;
        }

        var cashLedger = await _unitOfWork.Finance.ChartOfAccounts
            .FirstOrDefaultAsync(x => x.TenantId == tx.TenantId && x.Id == financeAccount.LedgerAccountId && !x.IsDeleted, cancellationToken)
            ?? throw new KeyNotFoundException($"Ledger account '{financeAccount.LedgerAccountId}' was not found.");
        if (!cashLedger.IsActive || !cashLedger.IsPostingAllowed)
            throw new InvalidOperationException($"Ledger account '{cashLedger.Code}' does not allow postings.");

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
            PostedBy = actor,
            CreatedTime = now,
            ModifiedTime = now
        };

        journal.Lines.Add(CreateJournalLine(journal.Id, cashLedger.Id, tx, tx.Amount, 0m, tx.Description));
        await AppendSalesRevenueSplitCreditLinesAsync(journal, tx.TenantId, tx.BranchId, split, tx.SourceDocumentId ?? string.Empty, now, cancellationToken);

        await _unitOfWork.Finance.AddJournalEntryAsync(journal, cancellationToken);
        ApplyAccountBalanceDelta(financeAccount, tx.Amount, FinanceMoney.CanonicalCurrency);
        tx.JournalEntryId = journal.Id;
        tx.Status = FinancialTransactionStatus.Completed;
    }

    private async Task AppendSalesRevenueSplitCreditLinesAsync(
        JournalEntry journal,
        string tenantId,
        string? branchId,
        (decimal Revenue, decimal Shipping, decimal Tax) split,
        string orderId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var neededCodes = new List<string>();
        if (split.Revenue > 0m) neededCodes.Add(RevenueAccountCode);
        if (split.Shipping > 0m) neededCodes.Add(ShippingRevenueAccountCode);
        if (split.Tax > 0m) neededCodes.Add(VatPayableAccountCode);

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(a => a.TenantId == tenantId && neededCodes.Contains(a.Code) && !a.IsDeleted)
            .ToDictionaryAsync(a => a.Code, StringComparer.Ordinal, cancellationToken);

        if (split.Revenue > 0m)
        {
            var rev = accounts[RevenueAccountCode];
            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = rev.Id,
                BranchId = branchId,
                DebitAmount = 0m,
                CreditAmount = split.Revenue,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = $"Sales revenue for order {orderId}",
                CreatedTime = now,
                ModifiedTime = now
            });
        }

        if (split.Shipping > 0m)
        {
            var ship = accounts[ShippingRevenueAccountCode];
            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = ship.Id,
                BranchId = branchId,
                DebitAmount = 0m,
                CreditAmount = split.Shipping,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = $"Shipping revenue for order {orderId}",
                CreatedTime = now,
                ModifiedTime = now
            });
        }

        if (split.Tax > 0m)
        {
            var vat = accounts[VatPayableAccountCode];
            journal.Lines.Add(new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = vat.Id,
                BranchId = branchId,
                DebitAmount = 0m,
                CreditAmount = split.Tax,
                Currency = FinanceMoney.CanonicalCurrency,
                ExchangeRateToBase = 1m,
                Description = $"VAT payable for order {orderId}",
                CreatedTime = now,
                ModifiedTime = now
            });
        }
    }

    private static CustomerReceivableDto ToCustomerReceivableDto(CustomerReceivable r, string? customerName)
    {
        var isOverdue = r.Status != CustomerReceivableStatus.Settled && r.RemainingAmount > 0m && r.DueDate.HasValue && r.DueDate.Value < DateTime.UtcNow;
        return new CustomerReceivableDto
        {
            Id = r.Id,
            TenantId = r.TenantId,
            BranchId = r.BranchId,
            CustomerId = r.CustomerId,
            CustomerName = customerName,
            OrderId = r.OrderId,
            PaymentId = r.PaymentId,
            JournalEntryId = r.JournalEntryId,
            OriginalAmount = r.OriginalAmount,
            PaidAmount = r.PaidAmount,
            RemainingAmount = r.RemainingAmount,
            DueDate = r.DueDate,
            Status = isOverdue ? CustomerReceivableStatus.Overdue : r.Status,
            IsOverdue = isOverdue,
            Notes = r.Notes,
            CreatedTime = r.CreatedTime
        };
    }

    private static SupplierPayableDto ToSupplierPayableDto(SupplierPayable p, string? supplierName)
    {
        var isOverdue = p.Status != SupplierPayableStatus.Settled && p.RemainingAmount > 0m && p.DueDate.HasValue && p.DueDate.Value < DateTime.UtcNow;
        return new SupplierPayableDto
        {
            Id = p.Id,
            TenantId = p.TenantId,
            BranchId = p.BranchId,
            SupplierId = p.SupplierId,
            SupplierName = supplierName,
            InventoryBatchId = p.InventoryBatchId,
            InvoiceNumber = p.InvoiceNumber,
            JournalEntryId = p.JournalEntryId,
            OriginalAmount = p.OriginalAmount,
            PaidAmount = p.PaidAmount,
            RemainingAmount = p.RemainingAmount,
            DueDate = p.DueDate,
            Status = isOverdue ? SupplierPayableStatus.Overdue : p.Status,
            IsOverdue = isOverdue,
            Notes = p.Notes,
            CreatedTime = p.CreatedTime
        };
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
