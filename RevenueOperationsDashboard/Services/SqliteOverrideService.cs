using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;
using RevenueOperationsDashboard.Models;

namespace RevenueOperationsDashboard.Services
{
    public class SqliteOverrideService
    {
        private readonly List<string> _candidateDbPaths = new();
        private readonly ILogger<SqliteOverrideService> _logger;
        private static readonly SemaphoreSlim _initLock = new(1, 1);
        private static bool _isInitialized = false;
        private static bool _isAvailable = true;
        private static string? _lastInitError;
        private string? _activeDbPath;
        private string? _activeConnectionString;

        public static readonly string[] KnownCards = new[] { "kpi1", "kpi2", "kpi3", "kpi4", "kpi5", "kpi7" };

        public static readonly (string Key, string LabelAm, string LabelEn, int Order)[] DefaultTaxTypes = new[]
        {
            ("ምንዳና ደመወዝ(1101)", "ምንዳና ደመወዝ (1101)", "Employment & Wages (1101)", 1),
            ("ንግድ ትርፍ(1103)", "ንግድ ትርፍ (1103)", "Business Profit (1103)", 2),
            ("የተጨማሪ እሴት ታክስ ድምር(1120-1199)", "የተጨማሪ እሴት ታክስ - VAT (1120-1199)", "Value Added Tax - VAT (1120-1199)", 3),
            ("የኪራይ ገቢ(1102)", "የኪራይ ገቢ (1102)", "Rental Income (1102)", 4),
            ("የማዘጋጃ ቤቶች ገቢ(1700-1799)", "የማዘጋጃ ቤቶች ገቢ (1700-1799)", "Municipal Revenues (1700-1799)", 5),
            ("ቤት ግብር(1701)", "ቤት ግብር (1701)", "Property Tax (1701)", 6)
        };

        public static readonly (string Key, string LabelAm, string LabelEn, int Order)[] DefaultMonths = new[]
        {
            ("ሃምሌ", "ሃምሌ", "Hamle", 1),
            ("ነሃሴ", "ነሃሴ", "Nehase", 2),
            ("መስከረም", "መስከረም", "Meskerem", 3),
            ("ጥቅምት", "ጥቅምት", "Tikimt", 4),
            ("ህዳር", "ህዳር", "Hidar", 5),
            ("ታህሳስ", "ታህሳስ", "Tahsas", 6),
            ("ጥር", "ጥር", "Tir", 7),
            ("የካቲት", "የካቲት", "Yekatit", 8),
            ("መጋቢት", "መጋቢት", "Megabit", 9),
            ("ሚያዚያ", "ሚያዚያ", "Miyazya", 10),
            ("ግንቦት", "ግንቦት", "Ginbot", 11),
            ("ሰኔ", "ሰኔ", "Sene", 12)
        };

        public string DatabasePath => _activeDbPath ?? _candidateDbPaths.FirstOrDefault() ?? "Unknown";

        public SqliteOverrideService(IWebHostEnvironment env, ILogger<SqliteOverrideService> logger)
        {
            _logger = logger;

            // In IIS, AppContext.BaseDirectory is the actual deployed application directory.
            // env.ContentRootPath might point to C:\Windows\System32\inetsrv in some IIS configurations.
            if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            {
                _candidateDbPaths.Add(Path.Combine(AppContext.BaseDirectory, "App_Data", "dashboard_overrides.db"));
            }
            if (!string.IsNullOrWhiteSpace(env.ContentRootPath))
            {
                var envPath = Path.Combine(env.ContentRootPath, "App_Data", "dashboard_overrides.db");
                if (!_candidateDbPaths.Contains(envPath, StringComparer.OrdinalIgnoreCase))
                {
                    _candidateDbPaths.Add(envPath);
                }
            }
            _candidateDbPaths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RevenueOperationsDashboard", "App_Data", "dashboard_overrides.db"));
            _candidateDbPaths.Add(Path.Combine(Path.GetTempPath(), "RevenueOperationsDashboard", "App_Data", "dashboard_overrides.db"));
        }

        private async Task EnsureDatabaseInitializedAsync()
        {
            if (_isInitialized) return;

            await _initLock.WaitAsync();
            try
            {
                if (_isInitialized) return;

                foreach (var dbPath in _candidateDbPaths)
                {
                    try
                    {
                        var dir = Path.GetDirectoryName(dbPath);
                        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        {
                            Directory.CreateDirectory(dir);
                        }

                        // Verify write access to directory
                        var probeFile = Path.Combine(dir!, $".write_test_{Guid.NewGuid():N}");
                        File.WriteAllText(probeFile, "ok");
                        File.Delete(probeFile);

                        var builder = new SqliteConnectionStringBuilder
                        {
                            DataSource = dbPath,
                            Mode = SqliteOpenMode.ReadWriteCreate,
                            Cache = SqliteCacheMode.Shared,
                            DefaultTimeout = 5
                        };
                        var connStr = builder.ToString();

                        using (var conn = new SqliteConnection(connStr))
                        {
                            await conn.OpenAsync();

                            try
                            {
                                await conn.ExecuteAsync("PRAGMA journal_mode = WAL;");
                            }
                            catch
                            {
                                // Fallback to default journal mode if WAL shared memory is restricted by IIS
                            }
                            await conn.ExecuteAsync("PRAGMA busy_timeout = 5000;");

                            const string initSql = @"
                                CREATE TABLE IF NOT EXISTS SystemSettings (
                                    SettingKey TEXT PRIMARY KEY,
                                    SettingValue TEXT NOT NULL,
                                    UpdatedAt TEXT NOT NULL,
                                    UpdatedBy TEXT NULL
                                );

                                CREATE TABLE IF NOT EXISTS TopCardOverrides (
                                    CardId TEXT NOT NULL,
                                    FiscalYearId TEXT NOT NULL,
                                    IsEnabled INTEGER NOT NULL DEFAULT 0,
                                    Actual REAL NULL,
                                    Target REAL NULL,
                                    UseHumanFormat INTEGER NOT NULL DEFAULT 1,
                                    ApplyOnlyAllBranches INTEGER NOT NULL DEFAULT 1,
                                    Notes TEXT NULL,
                                    UpdatedAt TEXT NOT NULL,
                                    UpdatedBy TEXT NULL,
                                    PRIMARY KEY (CardId, FiscalYearId)
                                );

                                CREATE TABLE IF NOT EXISTS SlideDataOverrides (
                                    SlideType TEXT NOT NULL,
                                    ItemKey TEXT NOT NULL,
                                    FiscalYearId TEXT NOT NULL,
                                    IsEnabled INTEGER NOT NULL DEFAULT 0,
                                    Actual REAL NULL,
                                    Target REAL NULL,
                                    OrderIndex INTEGER NOT NULL DEFAULT 0,
                                    ItemLabelAmharic TEXT NULL,
                                    ItemLabelEnglish TEXT NULL,
                                    Notes TEXT NULL,
                                    UpdatedAt TEXT NOT NULL,
                                    UpdatedBy TEXT NULL,
                                    PRIMARY KEY (SlideType, ItemKey, FiscalYearId)
                                );

                                INSERT OR IGNORE INTO SystemSettings (SettingKey, SettingValue, UpdatedAt, UpdatedBy)
                                VALUES ('TopCardsMode', 'Hybrid', datetime('now'), 'System');
                            ";

                            await conn.ExecuteAsync(initSql);

                            // Safe migrations for additional columns
                            var migrationSqls = new[]
                            {
                                "ALTER TABLE TopCardOverrides ADD COLUMN UseHumanFormat INTEGER NOT NULL DEFAULT 1;",
                                "ALTER TABLE TopCardOverrides ADD COLUMN CatAActual REAL NULL;",
                                "ALTER TABLE TopCardOverrides ADD COLUMN CatATarget REAL NULL;",
                                "ALTER TABLE TopCardOverrides ADD COLUMN CatBActual REAL NULL;",
                                "ALTER TABLE TopCardOverrides ADD COLUMN CatBTarget REAL NULL;"
                            };
                            foreach (var mSql in migrationSqls)
                            {
                                try
                                {
                                    await conn.ExecuteAsync(mSql);
                                }
                                catch
                                {
                                    // Column already exists
                                }
                            }
                        }

                        _activeDbPath = dbPath;
                        _activeConnectionString = connStr;
                        _isInitialized = true;
                        _isAvailable = true;
                        _lastInitError = null;
                        _logger.LogInformation("SQLite override database initialized successfully at: {Path}", dbPath);
                        return;
                    }
                    catch (Exception ex)
                    {
                        _lastInitError = ex.Message;
                        _logger.LogWarning(ex, "Failed to initialize SQLite at candidate path {Path}. Trying next candidate...", dbPath);
                    }
                }

                // If all candidates failed
                _isInitialized = true;
                _isAvailable = false;
                _logger.LogError("All SQLite candidates failed. Operating in pure SQL Server fallback mode. Last error: {Error}", _lastInitError);
            }
            finally
            {
                _initLock.Release();
            }
        }

        private async Task<SqliteConnection?> GetConnectionAsync()
        {
            await EnsureDatabaseInitializedAsync();
            if (!_isAvailable || string.IsNullOrEmpty(_activeConnectionString)) return null;

            try
            {
                var conn = new SqliteConnection(_activeConnectionString);
                await conn.OpenAsync();
                return conn;
            }
            catch (Exception ex)
            {
                _lastInitError = ex.Message;
                _logger.LogError(ex, "Failed to open SQLite connection to {Path}. Operating in fallback mode.", DatabasePath);
                return null;
            }
        }

        public async Task<string> GetTopCardsModeAsync()
        {
            try
            {
                using var conn = await GetConnectionAsync();
                if (conn == null) return "Auto";

                var mode = await conn.QueryFirstOrDefaultAsync<string>(
                    "SELECT SettingValue FROM SystemSettings WHERE SettingKey = 'TopCardsMode';"
                );
                return string.IsNullOrWhiteSpace(mode) ? "Hybrid" : mode;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error reading TopCardsMode from SQLite. Falling back to 'Auto'.");
                return "Auto";
            }
        }

        public async Task SetTopCardsModeAsync(string mode, string? updatedBy = "User")
        {
            try
            {
                using var conn = await GetConnectionAsync();
                if (conn == null)
                {
                    _logger.LogWarning("SQLite is unavailable; cannot set TopCardsMode.");
                    return;
                }

                const string sql = @"
                    INSERT INTO SystemSettings (SettingKey, SettingValue, UpdatedAt, UpdatedBy)
                    VALUES ('TopCardsMode', @Mode, datetime('now'), @UpdatedBy)
                    ON CONFLICT(SettingKey) DO UPDATE SET
                        SettingValue = excluded.SettingValue,
                        UpdatedAt = excluded.UpdatedAt,
                        UpdatedBy = excluded.UpdatedBy;
                ";
                await conn.ExecuteAsync(sql, new { Mode = mode, UpdatedBy = updatedBy });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to set TopCardsMode in SQLite.");
                throw new InvalidOperationException($"Failed to update TopCardsMode in SQLite at '{DatabasePath}': {ex.Message}", ex);
            }
        }

        public async Task<List<TopCardOverrideDto>> GetOverridesAsync(string fiscalYearId)
        {
            try
            {
                using var conn = await GetConnectionAsync();
                if (conn == null)
                {
                    return GetDefaultOverrides(fiscalYearId);
                }

                const string sql = @"
                    SELECT 
                        CardId,
                        FiscalYearId,
                        IsEnabled,
                        CAST(Actual AS TEXT) AS ActualRaw,
                        CAST(Target AS TEXT) AS TargetRaw,
                        CAST(CatAActual AS TEXT) AS CatAActualRaw,
                        CAST(CatATarget AS TEXT) AS CatATargetRaw,
                        CAST(CatBActual AS TEXT) AS CatBActualRaw,
                        CAST(CatBTarget AS TEXT) AS CatBTargetRaw,
                        UseHumanFormat,
                        ApplyOnlyAllBranches,
                        Notes,
                        UpdatedAt,
                        UpdatedBy
                    FROM TopCardOverrides
                    WHERE FiscalYearId = @FiscalYearId OR FiscalYearId = 'ALL'
                    ORDER BY CASE WHEN FiscalYearId = @FiscalYearId THEN 0 ELSE 1 END;
                ";
                var rows = (await conn.QueryAsync<SqliteTopCardRow>(sql, new { FiscalYearId = fiscalYearId })).ToList();
                var map = new Dictionary<string, TopCardOverrideDto>(StringComparer.OrdinalIgnoreCase);

                foreach (var r in rows)
                {
                    if (map.ContainsKey(r.CardId)) continue;

                    decimal? act = decimal.TryParse(r.ActualRaw, out var a) ? a : null;
                    decimal? tgt = decimal.TryParse(r.TargetRaw, out var t) ? t : null;
                    decimal? catAAct = decimal.TryParse(r.CatAActualRaw, out var aa) ? aa : null;
                    decimal? catATgt = decimal.TryParse(r.CatATargetRaw, out var at) ? at : null;
                    decimal? catBAct = decimal.TryParse(r.CatBActualRaw, out var ba) ? ba : null;
                    decimal? catBTgt = decimal.TryParse(r.CatBTargetRaw, out var bt) ? bt : null;
                    map[r.CardId] = new TopCardOverrideDto
                    {
                        CardId = r.CardId,
                        FiscalYearId = r.FiscalYearId,
                        IsEnabled = r.IsEnabled == 1,
                        Actual = act,
                        Target = tgt,
                        CatAActual = catAAct,
                        CatATarget = catATgt,
                        CatBActual = catBAct,
                        CatBTarget = catBTgt,
                        UseHumanFormat = r.UseHumanFormat == 1,
                        ApplyOnlyAllBranches = r.ApplyOnlyAllBranches == 1,
                        Notes = r.Notes,
                        UpdatedAt = DateTime.TryParse(r.UpdatedAt, out var dt) ? dt : DateTime.UtcNow,
                        UpdatedBy = r.UpdatedBy
                    };
                }

                var list = new List<TopCardOverrideDto>();
                foreach (var cardId in KnownCards)
                {
                    if (map.TryGetValue(cardId, out var existing))
                    {
                        list.Add(existing);
                    }
                    else
                    {
                        bool defaultHuman = cardId != "kpi7";
                        list.Add(new TopCardOverrideDto
                        {
                            CardId = cardId,
                            FiscalYearId = fiscalYearId,
                            IsEnabled = false,
                            Actual = null,
                            Target = null,
                            UseHumanFormat = defaultHuman,
                            ApplyOnlyAllBranches = true,
                            UpdatedAt = DateTime.UtcNow,
                            UpdatedBy = "SystemDefault"
                        });
                    }
                }
                return list;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching overrides for FiscalYearId {FiscalYearId}. Falling back to defaults.", fiscalYearId);
                return GetDefaultOverrides(fiscalYearId);
            }
        }

        private List<TopCardOverrideDto> GetDefaultOverrides(string fiscalYearId)
        {
            var list = new List<TopCardOverrideDto>();
            foreach (var cardId in KnownCards)
            {
                bool defaultHuman = cardId != "kpi7";
                list.Add(new TopCardOverrideDto
                {
                    CardId = cardId,
                    FiscalYearId = fiscalYearId,
                    IsEnabled = false,
                    Actual = null,
                    Target = null,
                    UseHumanFormat = defaultHuman,
                    ApplyOnlyAllBranches = true,
                    UpdatedAt = DateTime.UtcNow,
                    UpdatedBy = "SystemDefault"
                });
            }
            return list;
        }

        public async Task<Dictionary<string, TopCardOverrideDto>> GetActiveOverridesLookupAsync(string fiscalYearId)
        {
            var list = await GetOverridesAsync(fiscalYearId);
            return list.ToDictionary(k => k.CardId, v => v, StringComparer.OrdinalIgnoreCase);
        }

        public async Task SaveOverridesAsync(string fiscalYearId, List<TopCardOverrideDto> overrides, string? updatedBy = "User")
        {
            using var conn = await GetConnectionAsync();
            if (conn == null)
            {
                throw new InvalidOperationException($"SQLite storage is not writable at '{DatabasePath}'. Reason: {_lastInitError ?? "Could not establish database connection."}");
            }

            using var tx = conn.BeginTransaction();
            try
            {
                const string upsertSql = @"
                    INSERT INTO TopCardOverrides (
                        CardId, FiscalYearId, IsEnabled, Actual, Target, CatAActual, CatATarget, CatBActual, CatBTarget, UseHumanFormat, ApplyOnlyAllBranches, Notes, UpdatedAt, UpdatedBy
                    ) VALUES (
                        @CardId, @FiscalYearId, @IsEnabled, @Actual, @Target, @CatAActual, @CatATarget, @CatBActual, @CatBTarget, @UseHumanFormat, @ApplyOnlyAllBranches, @Notes, datetime('now'), @UpdatedBy
                    )
                    ON CONFLICT(CardId, FiscalYearId) DO UPDATE SET
                        IsEnabled = excluded.IsEnabled,
                        Actual = excluded.Actual,
                        Target = excluded.Target,
                        CatAActual = excluded.CatAActual,
                        CatATarget = excluded.CatATarget,
                        CatBActual = excluded.CatBActual,
                        CatBTarget = excluded.CatBTarget,
                        UseHumanFormat = excluded.UseHumanFormat,
                        ApplyOnlyAllBranches = excluded.ApplyOnlyAllBranches,
                        Notes = excluded.Notes,
                        UpdatedAt = excluded.UpdatedAt,
                        UpdatedBy = excluded.UpdatedBy;
                ";

                foreach (var item in overrides)
                {
                    decimal? effectiveActual = item.Actual;
                    decimal? effectiveTarget = item.Target;
                    if (string.Equals(item.CardId, "kpi2", StringComparison.OrdinalIgnoreCase))
                    {
                        if (item.CatAActual.HasValue || item.CatBActual.HasValue)
                            effectiveActual = (item.CatAActual ?? 0m) + (item.CatBActual ?? 0m);
                        if (item.CatATarget.HasValue || item.CatBTarget.HasValue)
                            effectiveTarget = (item.CatATarget ?? 0m) + (item.CatBTarget ?? 0m);
                    }

                    await conn.ExecuteAsync(upsertSql, new
                    {
                        CardId = item.CardId,
                        FiscalYearId = fiscalYearId,
                        IsEnabled = item.IsEnabled ? 1 : 0,
                        Actual = effectiveActual.HasValue ? (double?)effectiveActual.Value : null,
                        Target = effectiveTarget.HasValue ? (double?)effectiveTarget.Value : null,
                        CatAActual = item.CatAActual.HasValue ? (double?)item.CatAActual.Value : null,
                        CatATarget = item.CatATarget.HasValue ? (double?)item.CatATarget.Value : null,
                        CatBActual = item.CatBActual.HasValue ? (double?)item.CatBActual.Value : null,
                        CatBTarget = item.CatBTarget.HasValue ? (double?)item.CatBTarget.Value : null,
                        UseHumanFormat = item.UseHumanFormat ? 1 : 0,
                        ApplyOnlyAllBranches = item.ApplyOnlyAllBranches ? 1 : 0,
                        Notes = item.Notes,
                        UpdatedBy = updatedBy
                    }, transaction: tx);
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                try { tx.Rollback(); } catch { }
                _logger.LogError(ex, "Failed to save overrides in SQLite at {Path} for FiscalYearId {FiscalYearId}", DatabasePath, fiscalYearId);
                throw new InvalidOperationException($"Failed to write overrides to SQLite at '{DatabasePath}': {ex.Message}", ex);
            }
        }

        public async Task<TopCardSettingsStateDto> GetFullSettingsStateAsync(string fiscalYearId)
        {
            var mode = await GetTopCardsModeAsync();
            var overrides = await GetOverridesAsync(fiscalYearId);
            return new TopCardSettingsStateDto
            {
                TopCardsMode = mode,
                FiscalYearId = fiscalYearId,
                Overrides = overrides
            };
        }

        public async Task<List<SlideOverrideItemDto>> GetSlideOverridesAsync(string slideType, string fiscalYearId)
        {
            var isTaxType = string.Equals(slideType, "tax_types", StringComparison.OrdinalIgnoreCase);
            var defaults = isTaxType ? DefaultTaxTypes : DefaultMonths;

            try
            {
                using var conn = await GetConnectionAsync();
                if (conn == null)
                {
                    return GetDefaultSlideOverrides(slideType, fiscalYearId);
                }

                const string sql = @"
                    SELECT 
                        ItemKey,
                        FiscalYearId,
                        IsEnabled,
                        CAST(Actual AS TEXT) AS ActualRaw,
                        CAST(Target AS TEXT) AS TargetRaw,
                        OrderIndex,
                        ItemLabelAmharic,
                        ItemLabelEnglish,
                        Notes,
                        UpdatedAt,
                        UpdatedBy
                    FROM SlideDataOverrides
                    WHERE SlideType = @SlideType AND (FiscalYearId = @FiscalYearId OR FiscalYearId = 'ALL')
                    ORDER BY OrderIndex ASC;";

                var dbRows = (await conn.QueryAsync<SqliteSlideOverrideRow>(sql, new { SlideType = slideType, FiscalYearId = fiscalYearId })).ToList();
                var dbDict = dbRows.ToDictionary(k => k.ItemKey, v => v, StringComparer.OrdinalIgnoreCase);

                var list = new List<SlideOverrideItemDto>();
                foreach (var def in defaults)
                {
                    if (dbDict.TryGetValue(def.Key, out var row))
                    {
                        decimal? act = null;
                        if (!string.IsNullOrWhiteSpace(row.ActualRaw) && decimal.TryParse(row.ActualRaw, out var a))
                        {
                            act = a;
                        }
                        decimal? tgt = null;
                        if (!string.IsNullOrWhiteSpace(row.TargetRaw) && decimal.TryParse(row.TargetRaw, out var t))
                        {
                            tgt = t;
                        }

                        DateTime parsedUpdated = DateTime.UtcNow;
                        if (!string.IsNullOrWhiteSpace(row.UpdatedAt) && DateTime.TryParse(row.UpdatedAt, out var dt))
                        {
                            parsedUpdated = dt;
                        }

                        list.Add(new SlideOverrideItemDto
                        {
                            ItemKey = def.Key,
                            ItemLabelAmharic = string.IsNullOrWhiteSpace(row.ItemLabelAmharic) ? def.LabelAm : row.ItemLabelAmharic,
                            ItemLabelEnglish = string.IsNullOrWhiteSpace(row.ItemLabelEnglish) ? def.LabelEn : row.ItemLabelEnglish,
                            OrderIndex = row.OrderIndex > 0 ? (int)row.OrderIndex : def.Order,
                            IsEnabled = row.IsEnabled == 1,
                            Actual = act,
                            Target = tgt,
                            Notes = row.Notes,
                            UpdatedAt = parsedUpdated,
                            UpdatedBy = row.UpdatedBy
                        });
                    }
                    else
                    {
                        list.Add(new SlideOverrideItemDto
                        {
                            ItemKey = def.Key,
                            ItemLabelAmharic = def.LabelAm,
                            ItemLabelEnglish = def.LabelEn,
                            OrderIndex = def.Order,
                            IsEnabled = false,
                            Actual = null,
                            Target = null,
                            UpdatedAt = DateTime.UtcNow,
                            UpdatedBy = "SystemDefault"
                        });
                    }
                }

                return list;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching slide overrides for {SlideType} / {FiscalYearId}. Returning defaults.", slideType, fiscalYearId);
                return GetDefaultSlideOverrides(slideType, fiscalYearId);
            }
        }

        private List<SlideOverrideItemDto> GetDefaultSlideOverrides(string slideType, string fiscalYearId)
        {
            var isTaxType = string.Equals(slideType, "tax_types", StringComparison.OrdinalIgnoreCase);
            var defaults = isTaxType ? DefaultTaxTypes : DefaultMonths;

            return defaults.Select(d => new SlideOverrideItemDto
            {
                ItemKey = d.Key,
                ItemLabelAmharic = d.LabelAm,
                ItemLabelEnglish = d.LabelEn,
                OrderIndex = d.Order,
                IsEnabled = false,
                Actual = null,
                Target = null,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = "SystemDefault"
            }).ToList();
        }

        public async Task<Dictionary<string, SlideOverrideItemDto>> GetActiveSlideOverridesLookupAsync(string slideType, string fiscalYearId)
        {
            var list = await GetSlideOverridesAsync(slideType, fiscalYearId);
            return list.ToDictionary(k => k.ItemKey, v => v, StringComparer.OrdinalIgnoreCase);
        }

        public async Task SaveSlideOverridesAsync(string slideType, string fiscalYearId, List<SlideOverrideItemDto> items, string? updatedBy = "User")
        {
            using var conn = await GetConnectionAsync();
            if (conn == null)
            {
                throw new InvalidOperationException($"SQLite storage is not writable at '{DatabasePath}'. Reason: {_lastInitError ?? "Could not establish database connection."}");
            }

            using var tx = conn.BeginTransaction();
            try
            {
                const string upsertSql = @"
                    INSERT INTO SlideDataOverrides (
                        SlideType, ItemKey, FiscalYearId, IsEnabled, Actual, Target, OrderIndex, ItemLabelAmharic, ItemLabelEnglish, Notes, UpdatedAt, UpdatedBy
                    ) VALUES (
                        @SlideType, @ItemKey, @FiscalYearId, @IsEnabled, @Actual, @Target, @OrderIndex, @ItemLabelAmharic, @ItemLabelEnglish, @Notes, datetime('now'), @UpdatedBy
                    )
                    ON CONFLICT(SlideType, ItemKey, FiscalYearId) DO UPDATE SET
                        IsEnabled = excluded.IsEnabled,
                        Actual = excluded.Actual,
                        Target = excluded.Target,
                        OrderIndex = excluded.OrderIndex,
                        ItemLabelAmharic = excluded.ItemLabelAmharic,
                        ItemLabelEnglish = excluded.ItemLabelEnglish,
                        Notes = excluded.Notes,
                        UpdatedAt = excluded.UpdatedAt,
                        UpdatedBy = excluded.UpdatedBy;
                ";

                foreach (var item in items)
                {
                    await conn.ExecuteAsync(upsertSql, new
                    {
                        SlideType = slideType,
                        ItemKey = item.ItemKey,
                        FiscalYearId = fiscalYearId,
                        IsEnabled = item.IsEnabled ? 1 : 0,
                        Actual = item.Actual.HasValue ? (double?)item.Actual.Value : null,
                        Target = item.Target.HasValue ? (double?)item.Target.Value : null,
                        OrderIndex = item.OrderIndex,
                        ItemLabelAmharic = item.ItemLabelAmharic,
                        ItemLabelEnglish = item.ItemLabelEnglish,
                        Notes = item.Notes,
                        UpdatedBy = updatedBy
                    }, transaction: tx);
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                try { tx.Rollback(); } catch { }
                _logger.LogError(ex, "Failed to save slide overrides in SQLite at {Path} for {SlideType} / {FiscalYearId}", DatabasePath, slideType, fiscalYearId);
                throw new InvalidOperationException($"Failed to write slide overrides to SQLite at '{DatabasePath}': {ex.Message}", ex);
            }
        }

        public async Task<ExecutiveAdjustmentsStateDto> GetExecutiveAdjustmentsStateAsync(string fiscalYearId)
        {
            var mode = await GetTopCardsModeAsync();
            var topCardsTask = GetOverridesAsync(fiscalYearId);
            var taxTypesTask = GetSlideOverridesAsync("tax_types", fiscalYearId);
            var monthlyTask = GetSlideOverridesAsync("monthly_trend", fiscalYearId);

            await Task.WhenAll(topCardsTask, taxTypesTask, monthlyTask);

            return new ExecutiveAdjustmentsStateDto
            {
                FiscalYearId = fiscalYearId,
                TopCardsMode = mode,
                TopCards = await topCardsTask,
                TaxTypes = await taxTypesTask,
                MonthlyTrends = await monthlyTask
            };
        }

        private class SqliteSlideOverrideRow
        {
            public string ItemKey { get; set; } = string.Empty;
            public string FiscalYearId { get; set; } = string.Empty;
            public long IsEnabled { get; set; }
            public string? ActualRaw { get; set; }
            public string? TargetRaw { get; set; }
            public long OrderIndex { get; set; }
            public string? ItemLabelAmharic { get; set; }
            public string? ItemLabelEnglish { get; set; }
            public string? Notes { get; set; }
            public string? UpdatedAt { get; set; }
            public string? UpdatedBy { get; set; }
        }

        private class SqliteTopCardRow
        {
            public string CardId { get; set; } = string.Empty;
            public string FiscalYearId { get; set; } = string.Empty;
            public long IsEnabled { get; set; }
            public string? ActualRaw { get; set; }
            public string? TargetRaw { get; set; }
            public string? CatAActualRaw { get; set; }
            public string? CatATargetRaw { get; set; }
            public string? CatBActualRaw { get; set; }
            public string? CatBTargetRaw { get; set; }
            public long UseHumanFormat { get; set; }
            public long ApplyOnlyAllBranches { get; set; }
            public string? Notes { get; set; }
            public string? UpdatedAt { get; set; }
            public string? UpdatedBy { get; set; }
        }
    }
}
