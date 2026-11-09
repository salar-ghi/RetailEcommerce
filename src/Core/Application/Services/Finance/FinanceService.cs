namespace Application.Services;

public sealed class FinanceService : IFinanceService
{
    private const string RevenueAccountCode = "4000";
    private const string ExpenseAccountCode = "5000";
    private const string InventoryAccountCode = "1300";
    private const string CashAccountCode = "1100";
    private readonly IUnitOfWork _unitOfWork;

    public FinanceService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task EnsureDefaultsAsync(CancellationToken cancellationToken = default)
    {
        if (!await _unitOfWork.Finance.FinanceTenants.AnyAsync(x => x.Id == FinanceDefaults.TenantId, cancellationToken))
        {
            await _unitOfWork.Finance.AddTenantAsync(new FinanceTenant
            {
                Id = FinanceDefaults.TenantId,
                Code = "DEFAULT",
                Name = "Default Retail Tenant",
                BaseCurrency = FinanceCurrency.IRR,
                IsActive = true,
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow
            }, cancellationToken);
        }

        var accounts = new[]
        {
            (CashAccountCode, "Cash and Bank", LedgerAccountType.Asset, LedgerAccountNormalBalance.Debit),
            (InventoryAccountCode, "Inventory", LedgerAccountType.Asset, LedgerAccountNormalBalance.Debit),
            ("2100", "Accounts Payable", LedgerAccountType.Liability, LedgerAccountNormalBalance.Credit),
            ("2200", "Tax Payable", LedgerAccountType.Liability, LedgerAccountNormalBalance.Credit),
            ("3000", "Owner Equity", LedgerAccountType.Equity, LedgerAccountNormalBalance.Credit),
            (RevenueAccountCode, "Sales Revenue", LedgerAccountType.Revenue, LedgerAccountNormalBalance.Credit),
            ("4100", "Promotion Discounts", LedgerAccountType.ContraRevenue, LedgerAccountNormalBalance.Debit),
            (ExpenseAccountCode, "Operating Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
            ("5100", "Payroll Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
            ("5200", "Bill Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
            ("5300", "Cost of Goods Sold", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit)
        };

        var existingAccountCodes = (await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == FinanceDefaults.TenantId)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        var newAccounts = new List<ChartOfAccount>();
        foreach (var account in accounts)
        {
            if (!existingAccountCodes.Contains(account.Item1))
            {
                newAccounts.Add(new ChartOfAccount
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = FinanceDefaults.TenantId,
                    Code = account.Item1,
                    Name = account.Item2,
                    Type = account.Item3,
                    NormalBalance = account.Item4,
                    IsPostingAllowed = true,
                    IsSystemAccount = true,
                    IsActive = true,
                    CreatedTime = DateTime.UtcNow,
                    ModifiedTime = DateTime.UtcNow
                });

                existingAccountCodes.Add(account.Item1);
            }
        }

        if (newAccounts.Count > 0)
        {
            await _unitOfWork.Finance.AddChartOfAccountsAsync(newAccounts, cancellationToken);
        }

        if (!await _unitOfWork.Finance.FinanceBranches.AnyAsync(x => x.Id == "default-branch", cancellationToken))
        {
            await _unitOfWork.Finance.AddBranchAsync(new FinanceBranch
            {
                Id = "default-branch",
                TenantId = FinanceDefaults.TenantId,
                Code = "MAIN",
                Name = "Main Store",
                Type = FinanceBranchType.Supermarket,
                City = "Tehran",
                IsActive = true,
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow
            }, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync();

        var cashLedgerId = await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == FinanceDefaults.TenantId && x.Code == CashAccountCode)
            .Select(x => x.Id)
            .FirstAsync(cancellationToken);

        if (!await _unitOfWork.Finance.FinanceAccounts.AnyAsync(x => x.Id == "default-cash", cancellationToken))
        {
            await _unitOfWork.Finance.AddFinanceAccountAsync(new FinanceAccount
            {
                Id = "default-cash",
                TenantId = FinanceDefaults.TenantId,
                BranchId = "default-branch",
                LedgerAccountId = cashLedgerId,
                Name = "Main Cash / Bank",
                Type = FinanceAccountType.Cash,
                Currency = FinanceCurrency.IRR,
                CurrentBalance = 0m,
                RequiresReconciliation = true,
                IsActive = true,
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow
            }, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    // Branches
    public async Task<IReadOnlyList<FinanceBranchDto>> GetBranchesAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        await EnsureDefaultsAsync(cancellationToken);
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

        await EnsureDefaultsAsync(cancellationToken);

        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;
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
        await EnsureDefaultsAsync(cancellationToken);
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

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;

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

        FinanceCurrency currency = FinanceCurrency.IRR;
        if (!string.IsNullOrWhiteSpace(request.Currency) && Enum.TryParse<FinanceCurrency>(request.Currency, true, out var c))
        {
            currency = c;
        }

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
        await EnsureDefaultsAsync(cancellationToken);

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var lineAggs = await _unitOfWork.Finance.JournalEntryLines
            .Where(l => _unitOfWork.Finance.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.TenantId == tenantId && j.Status == JournalEntryStatus.Posted && !j.IsDeleted))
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

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;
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
        await EnsureDefaultsAsync(cancellationToken);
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

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;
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
        await EnsureDefaultsAsync(cancellationToken);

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
            Status = e.Entry.Status == JournalEntryStatus.Posted ? "posted" : "draft",
            TotalDebit = e.Lines.Sum(l => l.Debit),
            TotalCredit = e.Lines.Sum(l => l.Credit),
            Lines = e.Lines,
            CreatedBy = e.Entry.PostedBy,
            ApprovedBy = e.Entry.PostedBy,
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
        if (request.Lines == null || request.Lines.Count < 2)
        {
            throw new InvalidOperationException("Double-entry bookkeeping requires at least 2 journal lines.");
        }

        var totalDebit = request.Lines.Sum(l => Math.Round(l.Debit, 2));
        var totalCredit = request.Lines.Sum(l => Math.Round(l.Credit, 2));

        if (totalDebit <= 0 || totalCredit <= 0 || Math.Abs(totalDebit - totalCredit) > 0.009m)
        {
            throw new InvalidOperationException($"Journal entry must be balanced. Total Debit ({totalDebit}) != Total Credit ({totalCredit}).");
        }

        foreach (var line in request.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.AccountId))
            {
                throw new ArgumentException("Each journal line must specify a ledger account.");
            }
            if (line.Debit <= 0 && line.Credit <= 0)
            {
                throw new ArgumentException("Each journal line must specify either a debit or credit amount.");
            }
        }

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;

        DateTime accountingDate = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Date) && DateTime.TryParse(request.Date, out var parsedDate))
        {
            accountingDate = parsedDate;
        }

        var journalNumber = !string.IsNullOrWhiteSpace(request.EntryNumber)
            ? request.EntryNumber.Trim()
            : await NextJournalNumberAsync(tenantId, cancellationToken);

        var journal = new JournalEntry
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            JournalNumber = journalNumber,
            AccountingDate = accountingDate,
            Status = JournalEntryStatus.Posted,
            BranchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId,
            Description = request.Description,
            PostedOn = DateTime.UtcNow,
            PostedBy = "System",
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        var lineDtos = new List<JournalEntryLineDto>();
        foreach (var l in request.Lines)
        {
            var lineEntity = new JournalEntryLine
            {
                Id = Guid.NewGuid().ToString(),
                JournalEntryId = journal.Id,
                LedgerAccountId = l.AccountId,
                CostCenterId = string.IsNullOrWhiteSpace(l.CostCenterId) ? null : l.CostCenterId,
                BranchId = journal.BranchId,
                DebitAmount = Math.Round(l.Debit, 2),
                CreditAmount = Math.Round(l.Credit, 2),
                Currency = FinanceCurrency.IRR,
                ExchangeRateToBase = 1m,
                Description = l.Description,
                CreatedTime = DateTime.UtcNow,
                ModifiedTime = DateTime.UtcNow
            };
            journal.Lines.Add(lineEntity);

            // If account is linked to a FinanceAccount, synchronize current balance
            var financeAcc = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(l.AccountId, tenantId, cancellationToken);
            if (financeAcc == null)
            {
                financeAcc = await _unitOfWork.Finance.FinanceAccounts
                    .AsTracking()
                    .FirstOrDefaultAsync(a => a.TenantId == tenantId && a.LedgerAccountId == l.AccountId && !a.IsDeleted, cancellationToken);
            }
            if (financeAcc != null)
            {
                financeAcc.CurrentBalance += (lineEntity.DebitAmount - lineEntity.CreditAmount);
                financeAcc.ModifiedTime = DateTime.UtcNow;
            }

            lineDtos.Add(new JournalEntryLineDto
            {
                Id = lineEntity.Id,
                AccountId = lineEntity.LedgerAccountId,
                CostCenterId = lineEntity.CostCenterId,
                Debit = lineEntity.DebitAmount,
                Credit = lineEntity.CreditAmount,
                Description = lineEntity.Description
            });
        }

        await _unitOfWork.Finance.AddJournalEntryAsync(journal, cancellationToken);
        await _unitOfWork.SaveChangesAsync();

        return new JournalEntryDto
        {
            Id = journal.Id,
            EntryNumber = journal.JournalNumber,
            Date = journal.AccountingDate.ToString("o"),
            Description = journal.Description ?? string.Empty,
            BranchId = journal.BranchId,
            Status = "posted",
            TotalDebit = totalDebit,
            TotalCredit = totalCredit,
            Lines = lineDtos,
            CreatedAt = journal.CreatedTime.ToString("o")
        };
    }

    // Trial Balance
    public async Task<IReadOnlyList<TrialBalanceItemDto>> GetTrialBalanceAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        await EnsureDefaultsAsync(cancellationToken);

        var accounts = await _unitOfWork.Finance.ChartOfAccounts
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

        var queryLines = _unitOfWork.Finance.JournalEntryLines
            .Where(l => _unitOfWork.Finance.JournalEntries.Any(j => j.Id == l.JournalEntryId && j.TenantId == tenantId && j.Status == JournalEntryStatus.Posted && !j.IsDeleted && (branchId == null || j.BranchId == branchId)));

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
        await EnsureDefaultsAsync(cancellationToken);
        return await _unitOfWork.Finance.FinancialTransactions
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && (branchId == null || x.BranchId == branchId) && (status == null || x.Status == status))
            .OrderByDescending(x => x.TransactionDate)
            .ThenByDescending(x => x.CreatedTime)
            .Select(x => ToTransactionDto(x))
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<FinancialTransactionDto>> GetTransactionsPagedAsync(TransactionQueryParams query, CancellationToken cancellationToken = default)
    {
        await EnsureDefaultsAsync(cancellationToken);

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
        await EnsureDefaultsAsync(cancellationToken);
        var tx = await BuildAndPostTransactionAsync(request, 0, cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        return ToTransactionDto(tx);
    }

    public async Task<FinancialTransactionDto?> UpdateTransactionAsync(string id, UpdateFinancialTransactionDto request, CancellationToken cancellationToken = default)
    {
        var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, cancellationToken);
        if (tx is null) return null;
        if (tx.Status == FinancialTransactionStatus.Completed || tx.Status == FinancialTransactionStatus.Reversed)
        {
            throw new InvalidOperationException("Posted financial transactions cannot be edited; create a reversal instead.");
        }

        ValidateTransactionRequest(request);
        tx.SourceDocumentType = request.SourceDocumentType;
        tx.SourceDocumentId = request.SourceDocumentId;
        tx.Direction = request.Direction;
        tx.Amount = FinanceMoney.Normalize(request.Amount, request.Currency);
        tx.Currency = request.Currency;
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
            await PostTransactionAsync(tx, null, 0, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync();
        return ToTransactionDto(tx);
    }

    public async Task<FinancialTransactionDto?> ApproveTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default)
    {
        var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, cancellationToken);
        if (tx is null) return null;
        if (tx.Status != FinancialTransactionStatus.PendingApproval && tx.Status != FinancialTransactionStatus.Scheduled)
        {
            throw new InvalidOperationException("Only pending or scheduled transactions can be approved.");
        }

        tx.Status = FinancialTransactionStatus.Completed;
        tx.ApprovedBy = request.ApproverUserId;
        tx.ApprovedOn = DateTime.UtcNow;
        tx.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.Finance.AddApprovalLogAsync(CreateApprovalLog(tx, request, ApprovalDecision.Approved), cancellationToken);
        await PostTransactionAsync(tx, request.ApproverUserId, 0, cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        return ToTransactionDto(tx);
    }

    public async Task<FinancialTransactionDto?> RejectTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default)
    {
        var tx = await _unitOfWork.Finance.GetTransactionForUpdateAsync(id, cancellationToken);
        if (tx is null) return null;
        tx.Status = FinancialTransactionStatus.Rejected;
        tx.ApprovedBy = request.ApproverUserId;
        tx.ApprovedOn = DateTime.UtcNow;
        tx.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.Finance.AddApprovalLogAsync(CreateApprovalLog(tx, request, ApprovalDecision.Rejected), cancellationToken);
        await _unitOfWork.SaveChangesAsync();
        return ToTransactionDto(tx);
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
        await EnsureDefaultsAsync(cancellationToken);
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

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;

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

        var bill = new RecurringFinancialObligation
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Name = request.Name.Trim(),
            Category = string.IsNullOrWhiteSpace(request.Category) ? "utility" : request.Category.Trim(),
            Amount = Math.Round(request.Amount, 2),
            Currency = FinanceCurrency.IRR,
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
        if (request.Amount.HasValue && request.Amount.Value > 0) bill.Amount = Math.Round(request.Amount.Value, 2);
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
        var bill = await _unitOfWork.Finance.GetBillForUpdateAsync(id, tenantId, cancellationToken);
        if (bill is null) throw new KeyNotFoundException($"Bill '{id}' was not found.");

        var accountId = string.IsNullOrWhiteSpace(request.AccountId) ? bill.FinanceAccountId : request.AccountId;
        var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(accountId, tenantId, cancellationToken);
        if (account is null) throw new KeyNotFoundException($"Finance account '{accountId}' was not found.");

        DateTime paymentDate = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.PaymentDate) && DateTime.TryParse(request.PaymentDate, out var pd))
        {
            paymentDate = pd;
        }

        // 1. Create Transaction
        var tx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = await NextTransactionCodeAsync(tenantId, cancellationToken),
            Status = FinancialTransactionStatus.Completed,
            SourceDocumentType = FinanceSourceDocumentType.RecurringBill,
            SourceDocumentId = bill.Id,
            Direction = FinanceTransactionDirection.Credit,
            Amount = bill.Amount,
            Currency = bill.Currency,
            PaymentMethod = FinancePaymentMethod.BankTransfer,
            FinanceAccountId = account.Id,
            BranchId = bill.BranchId,
            Category = bill.Category,
            CounterpartyName = bill.VendorName,
            Description = !string.IsNullOrWhiteSpace(request.Note) ? request.Note : $"Payment for {bill.Name}",
            TransactionDate = paymentDate,
            IsAutomated = false,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };
        await _unitOfWork.Finance.AddTransactionAsync(tx, cancellationToken);

        // 2. Post Journal Entry (Debit: Bill Expense "5200", Credit: Account LedgerAccount)
        await PostTransactionAsync(tx, null, 0, cancellationToken);

        // 3. Advance Next Due Date
        bill.NextDueDate = bill.Cycle switch
        {
            RecurrenceCycle.Weekly => bill.NextDueDate.AddDays(7),
            RecurrenceCycle.Monthly => bill.NextDueDate.AddMonths(1),
            RecurrenceCycle.Quarterly => bill.NextDueDate.AddMonths(3),
            RecurrenceCycle.Yearly => bill.NextDueDate.AddYears(1),
            _ => bill.NextDueDate.AddMonths(1)
        };
        bill.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync();
        return new PayBillResultDto { Success = true, TransactionId = tx.Id };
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

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;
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

        var bonus = request.Bonus ?? 0m;
        var deductions = request.Deductions ?? 0m;
        var netPay = request.NetPay ?? Math.Max(0m, request.BaseSalary + bonus - deductions);

        var line = new PayrollLine
        {
            Id = Guid.NewGuid().ToString(),
            PayrollRunId = run.Id,
            EmployeeId = string.IsNullOrWhiteSpace(request.EmployeeId) ? $"EMP-{Guid.NewGuid().ToString()[..6].ToUpper()}" : request.EmployeeId.Trim(),
            EmployeeName = request.EmployeeName.Trim(),
            Position = request.Position?.Trim(),
            BranchId = run.BranchId,
            BaseSalary = Math.Round(request.BaseSalary, 2),
            Bonus = Math.Round(bonus, 2),
            Deductions = Math.Round(deductions, 2),
            NetPay = Math.Round(netPay, 2),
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
        var line = await _unitOfWork.Finance.GetPayrollLineForUpdateAsync(id, cancellationToken);
        if (line is null) throw new KeyNotFoundException($"Payroll entry '{id}' was not found.");

        var run = await _unitOfWork.Finance.GetPayrollRunForUpdateAsync(line.PayrollRunId, tenantId, cancellationToken);
        if (run is null) throw new KeyNotFoundException($"Payroll run for '{id}' was not found.");

        var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.AccountId, tenantId, cancellationToken);
        if (account is null) throw new KeyNotFoundException($"Finance account '{request.AccountId}' was not found.");

        // 1. Transaction
        var tx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tenantId,
            Code = await NextTransactionCodeAsync(tenantId, cancellationToken),
            Status = FinancialTransactionStatus.Completed,
            SourceDocumentType = FinanceSourceDocumentType.Payroll,
            SourceDocumentId = line.Id,
            Direction = FinanceTransactionDirection.Credit,
            Amount = line.NetPay,
            Currency = run.Currency,
            PaymentMethod = FinancePaymentMethod.BankTransfer,
            FinanceAccountId = account.Id,
            BranchId = line.BranchId,
            Category = "Salary",
            CounterpartyName = line.EmployeeName,
            Description = !string.IsNullOrWhiteSpace(request.Note) ? request.Note : $"Payroll payment to {line.EmployeeName}",
            TransactionDate = DateTime.UtcNow,
            IsAutomated = false,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };
        await _unitOfWork.Finance.AddTransactionAsync(tx, cancellationToken);

        // 2. Journal Entry
        await PostTransactionAsync(tx, null, 0, cancellationToken);

        // 3. Mark Run as Paid if all lines are paid
        var remainingUnpaidLines = await _unitOfWork.Finance.PayrollLines
            .Where(l => l.PayrollRunId == run.Id && l.Id != line.Id && !l.IsDeleted &&
                        !_unitOfWork.Finance.FinancialTransactions.Any(t => t.SourceDocumentType == FinanceSourceDocumentType.Payroll && t.SourceDocumentId == l.Id && t.Status == FinancialTransactionStatus.Completed))
            .AnyAsync(cancellationToken);

        if (!remainingUnpaidLines)
        {
            run.Status = PayrollRunStatus.Paid;
            run.PaidOn = DateTime.UtcNow;
            run.ModifiedTime = DateTime.UtcNow;
        }

        await _unitOfWork.SaveChangesAsync();
        return new PayBillResultDto { Success = true, TransactionId = tx.Id };
    }

    public async Task<RunPayrollCycleResultDto> RunPayrollCycleAsync(RunPayrollCycleDto request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId)) throw new ArgumentException("Payment account is required.");

        await EnsureDefaultsAsync(cancellationToken);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? FinanceDefaults.TenantId : request.TenantId;

        var account = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(request.AccountId, tenantId, cancellationToken);
        if (account is null) throw new KeyNotFoundException($"Finance account '{request.AccountId}' was not found.");

        var branchId = string.IsNullOrWhiteSpace(request.BranchId) || request.BranchId == "all" ? null : request.BranchId;

        var runs = await _unitOfWork.Finance.PayrollRuns
            .AsTracking()
            .Where(r => r.TenantId == tenantId && r.PeriodCode == request.Period && (branchId == null || r.BranchId == branchId) && !r.IsDeleted)
            .ToListAsync(cancellationToken);

        int processed = 0;
        decimal totalAmount = 0m;

        foreach (var run in runs)
        {
            var lines = await _unitOfWork.Finance.PayrollLines
                .Where(l => l.PayrollRunId == run.Id && !l.IsDeleted)
                .ToListAsync(cancellationToken);

            var alreadyPaidLineIds = await _unitOfWork.Finance.FinancialTransactions
                .Where(t => t.TenantId == tenantId && t.SourceDocumentType == FinanceSourceDocumentType.Payroll && t.SourceDocumentId != null && t.Status == FinancialTransactionStatus.Completed && !t.IsDeleted)
                .Select(t => t.SourceDocumentId!)
                .ToListAsync(cancellationToken);

            var unpaidLines = lines.Where(l => !alreadyPaidLineIds.Contains(l.Id)).ToList();

            foreach (var line in unpaidLines)
            {
                var tx = new FinancialTransaction
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    Code = await NextTransactionCodeAsync(tenantId, cancellationToken, processed),
                    Status = FinancialTransactionStatus.Completed,
                    SourceDocumentType = FinanceSourceDocumentType.Payroll,
                    SourceDocumentId = line.Id,
                    Direction = FinanceTransactionDirection.Credit,
                    Amount = line.NetPay,
                    Currency = run.Currency,
                    PaymentMethod = FinancePaymentMethod.BankTransfer,
                    FinanceAccountId = account.Id,
                    BranchId = line.BranchId,
                    Category = "Salary",
                    CounterpartyName = line.EmployeeName,
                    Description = $"Payroll cycle {request.Period} payment to {line.EmployeeName}",
                    TransactionDate = DateTime.UtcNow,
                    IsAutomated = true,
                    CreatedTime = DateTime.UtcNow,
                    ModifiedTime = DateTime.UtcNow
                };
                await _unitOfWork.Finance.AddTransactionAsync(tx, cancellationToken);
                await PostTransactionAsync(tx, null, processed, cancellationToken);

                processed++;
                totalAmount += line.NetPay;
            }

            run.Status = PayrollRunStatus.Paid;
            run.PaidOn = DateTime.UtcNow;
            run.ModifiedTime = DateTime.UtcNow;
        }

        await _unitOfWork.SaveChangesAsync();
        return new RunPayrollCycleResultDto
        {
            Success = true,
            ProcessedCount = processed,
            TotalAmount = totalAmount
        };
    }

    // Overview & Reports
    public async Task<FinanceOverviewDto> GetOverviewAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default)
    {
        var tx = FilterCompletedTransactions(tenantId, from, to);
        if (!string.IsNullOrWhiteSpace(branchId) && branchId != "all")
        {
            tx = tx.Where(x => x.BranchId == branchId);
        }

        var income = await tx.Where(x => x.Direction == FinanceTransactionDirection.Debit).SumAsync(x => x.Amount, cancellationToken);
        var expense = await tx.Where(x => x.Direction == FinanceTransactionDirection.Credit).SumAsync(x => x.Amount, cancellationToken);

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

        return new FinanceOverviewDto
        {
            TotalIncome = income,
            TotalExpense = expense,
            CashOnHand = await accountsQuery.SumAsync(x => x.CurrentBalance, cancellationToken),
            PendingApprovals = await pending.CountAsync(cancellationToken),
            PendingApprovalAmount = await pending.SumAsync(x => x.Amount, cancellationToken),
            ScheduledPayments = await _unitOfWork.Finance.FinancialTransactions.CountAsync(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.Scheduled && !x.IsDeleted && (branchId == null || x.BranchId == branchId), cancellationToken),
            BranchCount = await _unitOfWork.Finance.FinanceBranches.CountAsync(x => x.TenantId == tenantId && x.IsActive && !x.IsDeleted, cancellationToken),
            Currency = FinanceCurrency.IRR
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
                Income = g.Where(x => x.Direction == FinanceTransactionDirection.Debit).Sum(x => x.Amount),
                Expense = g.Where(x => x.Direction == FinanceTransactionDirection.Credit).Sum(x => x.Amount)
            })
            .ToListAsync(cancellationToken);

        return branches.Select(branch =>
        {
            var row = grouped.FirstOrDefault(x => x.BranchId == branch.Id);
            return new BranchPerformanceDto
            {
                BranchId = branch.Id,
                BranchName = branch.Name,
                Income = row?.Income ?? 0m,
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

        await EnsureDefaultsAsync(cancellationToken);

        var results = new List<FinancialTransactionDto>();
        var orderIds = requestList.Select(r => r.OrderId).Distinct().ToList();
        var ordersDict = new Dictionary<string, Order>();

        foreach (var orderId in orderIds)
        {
            if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException("Order id is required.");
            var order = await _unitOfWork.Orders.GetOrderWithItemsAsync(orderId)
                ?? throw new KeyNotFoundException($"Order {orderId} was not found.");
            if (order.IsDeleted) throw new KeyNotFoundException($"Order {orderId} was not found.");
            if (order.TotalAmount <= 0m) throw new InvalidOperationException("Cannot post a zero or negative order total.");
            ordersDict[orderId] = order;
        }

        for (int i = 0; i < requestList.Count; i++)
        {
            var request = requestList[i];
            var order = ordersDict[request.OrderId];
            var createDto = new CreateFinancialTransactionDto
            {
                TenantId = request.TenantId,
                SourceDocumentType = FinanceSourceDocumentType.SalesOrder,
                SourceDocumentId = order.Id,
                Direction = FinanceTransactionDirection.Debit,
                Amount = order.TotalAmount,
                Currency = FinanceCurrency.IRR,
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

            var tx = await BuildAndPostTransactionAsync(createDto, i, cancellationToken);
            results.Add(ToTransactionDto(tx));
        }

        await _unitOfWork.SaveChangesAsync();
        return results;
    }

    private IQueryable<FinancialTransaction> FilterCompletedTransactions(string tenantId, DateTime? from, DateTime? to)
    {
        return _unitOfWork.Finance.FinancialTransactions.Where(x => x.TenantId == tenantId && x.Status == FinancialTransactionStatus.Completed && !x.IsDeleted && (from == null || x.TransactionDate >= from) && (to == null || x.TransactionDate <= to));
    }

    private async Task<FinancialTransaction> BuildAndPostTransactionAsync(CreateFinancialTransactionDto request, int indexOffset, CancellationToken cancellationToken)
    {
        ValidateTransactionRequest(request);

        var amount = FinanceMoney.Normalize(request.Amount, request.Currency);
        var status = request.AutoPost ? FinancialTransactionStatus.Completed : FinancialTransactionStatus.PendingApproval;

        DateTime txDate = request.TransactionDate ?? DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(request.Date) && DateTime.TryParse(request.Date, out var parsedDate))
        {
            txDate = parsedDate;
        }

        var tx = new FinancialTransaction
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = request.TenantId,
            Code = await NextTransactionCodeAsync(request.TenantId, cancellationToken, indexOffset),
            Status = status,
            SourceDocumentType = request.SourceDocumentType,
            SourceDocumentId = request.SourceDocumentId,
            Direction = request.Direction,
            Amount = amount,
            Currency = request.Currency,
            PaymentMethod = request.PaymentMethod,
            FinanceAccountId = request.FinanceAccountId,
            BranchId = request.BranchId,
            CostCenterId = request.CostCenterId,
            Category = request.Category,
            CounterpartyId = request.CounterpartyId,
            CounterpartyName = request.CounterpartyName,
            Description = request.Description,
            TransactionDate = txDate,
            IsAutomated = request.SourceDocumentType != FinanceSourceDocumentType.ManualJournal,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            var dto = new FinancialTransactionDto { Type = request.Type };
            tx.SourceDocumentType = dto.SourceDocumentType;
            tx.Direction = dto.Direction;
        }

        if (!string.IsNullOrWhiteSpace(request.Method))
        {
            var dto = new FinancialTransactionDto { Method = request.Method };
            tx.PaymentMethod = dto.PaymentMethod;
        }

        await _unitOfWork.Finance.AddTransactionAsync(tx, cancellationToken);

        if (request.AutoPost)
        {
            await PostTransactionAsync(tx, null, indexOffset, cancellationToken);
        }

        return tx;
    }

    private async Task PostTransactionAsync(FinancialTransaction tx, string? userId, int indexOffset, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(tx.JournalEntryId)) return;

        var financeAccount = await _unitOfWork.Finance.GetFinanceAccountForUpdateAsync(tx.FinanceAccountId, tx.TenantId, cancellationToken)
            ?? throw new KeyNotFoundException($"Finance account {tx.FinanceAccountId} was not found.");
        if (financeAccount.Currency != tx.Currency)
        {
            throw new InvalidOperationException("Transaction currency must match the finance account currency.");
        }

        var offsetAccount = await ResolveOffsetLedgerAccountAsync(tx, cancellationToken);
        var journal = new JournalEntry
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = tx.TenantId,
            JournalNumber = await NextJournalNumberAsync(tx.TenantId, cancellationToken, indexOffset),
            AccountingDate = tx.TransactionDate,
            Status = JournalEntryStatus.Posted,
            SourceDocumentType = tx.SourceDocumentType,
            SourceDocumentId = tx.SourceDocumentId,
            BranchId = tx.BranchId,
            Description = tx.Description,
            PostedOn = DateTime.UtcNow,
            PostedBy = userId,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };

        var cashDebit = tx.Direction == FinanceTransactionDirection.Debit ? tx.Amount : 0m;
        var cashCredit = tx.Direction == FinanceTransactionDirection.Credit ? tx.Amount : 0m;
        var offsetDebit = tx.Direction == FinanceTransactionDirection.Credit ? tx.Amount : 0m;
        var offsetCredit = tx.Direction == FinanceTransactionDirection.Debit ? tx.Amount : 0m;

        journal.Lines.Add(CreateJournalLine(journal.Id, financeAccount.LedgerAccountId, tx, cashDebit, cashCredit, tx.Description));
        journal.Lines.Add(CreateJournalLine(journal.Id, offsetAccount.Id, tx, offsetDebit, offsetCredit, tx.Category));
        await _unitOfWork.Finance.AddJournalEntryAsync(journal, cancellationToken);

        financeAccount.CurrentBalance = FinanceMoney.NormalizeSigned(financeAccount.CurrentBalance + (tx.Direction == FinanceTransactionDirection.Debit ? tx.Amount : -tx.Amount), financeAccount.Currency);
        financeAccount.ModifiedTime = DateTime.UtcNow;
        tx.JournalEntryId = journal.Id;
        tx.Status = FinancialTransactionStatus.Completed;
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
            Currency = tx.Currency,
            ExchangeRateToBase = 1m,
            Description = description,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        };
    }

    private async Task<ChartOfAccount> ResolveOffsetLedgerAccountAsync(FinancialTransaction tx, CancellationToken cancellationToken)
    {
        var code = tx.SourceDocumentType switch
        {
            FinanceSourceDocumentType.SalesOrder or FinanceSourceDocumentType.CustomerRefund => RevenueAccountCode,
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

    private async Task<string> NextTransactionCodeAsync(string tenantId, CancellationToken cancellationToken, int offset = 0)
    {
        var count = await _unitOfWork.Finance.FinancialTransactions.CountAsync(x => x.TenantId == tenantId, cancellationToken) + 1 + offset;
        return $"FT-{DateTime.UtcNow:yyyyMMdd}-{count:000000}";
    }

    private async Task<string> NextJournalNumberAsync(string tenantId, CancellationToken cancellationToken, int offset = 0)
    {
        var count = await _unitOfWork.Finance.JournalEntries.CountAsync(x => x.TenantId == tenantId, cancellationToken) + 1 + offset;
        return $"JE-{DateTime.UtcNow:yyyyMMdd}-{count:000000}";
    }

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
