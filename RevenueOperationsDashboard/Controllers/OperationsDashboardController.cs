using Microsoft.AspNetCore.Mvc;  
using Microsoft.Extensions.Caching.Memory;
using RevenueOperationsDashboard.Models;  
using RevenueOperationsDashboard.Services;

namespace RevenueOperationsDashboard.Controllers  
{  
    [ApiController]  
    [Route("api/dashboard")]  
    public class OperationsDashboardController : ControllerBase  
    {  
        private readonly DashboardRepository _repo;
        private readonly IConfiguration _config;
        private readonly IMemoryCache _cache;
        private readonly SqliteOverrideService _sqliteService;
        private static long _topCardsCacheVersion = 1;
        private static long _slidesCacheVersion = 1;

        public static void InvalidateTopCardsCache() => Interlocked.Increment(ref _topCardsCacheVersion);
        public static void InvalidateSlidesCache() => Interlocked.Increment(ref _slidesCacheVersion);

        public OperationsDashboardController(DashboardRepository repo, IConfiguration config, IMemoryCache cache, SqliteOverrideService sqliteService)  
        {  
            _repo = repo;  
            _config = config;
            _cache = cache;
            _sqliteService = sqliteService;
        }

        [HttpGet("config")]
        public IActionResult GetConfig()
        {
            var config = _config.GetSection("DashboardSettings").Get<DashboardConfigDto>();
            if (config == null) return NotFound("DashboardSettings not found in configuration.");
            return Ok(config);
        }

        [HttpGet("tax-type-performance")]  
        public async Task<IActionResult> GetTaxTypePerformance([FromQuery] DashboardFilterDto filters)  
        {
            string cacheKey = $"tax_type_perf_{_slidesCacheVersion}_{filters.FiscalYearId}_{filters.ParentId}_{filters.PlanItemId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}_{filters.CalculationMode}_{filters.Lang ?? "am"}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetTaxTypePerformanceAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("monthly-trend")]  
        public async Task<IActionResult> GetMonthlyTrend([FromQuery] DashboardFilterDto filters)  
        {
            string cacheKey = $"monthly_trend_{_slidesCacheVersion}_{filters.FiscalYearId}_{filters.ParentId}_{filters.PlanItemId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}_{filters.Lang ?? "am"}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetMonthlyTrendAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("yoy-monthly-trend")]
        public async Task<IActionResult> GetYoYMonthlyTrend([FromQuery] DashboardFilterDto filters)
        {
            try
            {
                string cacheKey = $"yoy_monthly_trend_{filters.FiscalYearId}_{filters.ParentId}_{filters.PlanItemId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}_{filters.Lang ?? "am"}";
                var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                    return await _repo.GetYoYMonthlyTrendAsync(filters);
                });
                return Ok(data);
            }
            catch
            {
                return StatusCode(500, "Internal server error");
            }
        }

        [HttpGet("daily-trend")]
        public async Task<IActionResult> GetDailyTrend([FromQuery] DashboardFilterDto filters)
        {
            string cacheKey = $"daily_trend_{filters.FiscalYearId}_{filters.ParentId}_{filters.PlanItemId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetDailyTrendAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("weekly-report")]
        public async Task<IActionResult> GetWeeklyReport([FromQuery] DashboardFilterDto filters, [FromQuery] bool refresh = false)
        {
            string cacheKey = $"weekly_report_{filters.FiscalYearId}_{filters.ParentId}_{filters.PlanItemId}_{filters.StartDate}_{filters.EndDate}_{filters.Lang ?? "am"}";
            if (refresh)
            {
                _cache.Remove(cacheKey);
                _repo.InvalidateRecordedDateCache(filters.FiscalYearId);
            }
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetWeeklyReportAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("branch-ranking")]  
        public async Task<IActionResult> GetBranchRanking([FromQuery] DashboardFilterDto filters)  
        {
            string cacheKey = $"branch_ranking_{filters.FiscalYearId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}_{filters.CalculationMode}_{filters.Lang ?? "am"}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetBranchRankingAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("branch-volumes")]  
        public async Task<IActionResult> GetBranchVolumes([FromQuery] DashboardFilterDto filters)  
        {
            string cacheKey = $"branch_volumes_{filters.FiscalYearId}_{filters.PlanItemId}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetBranchVolumesAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("filter-options")]  
        public async Task<IActionResult> GetFilterOptions()  
        {
            const string cacheKey = "filter_options";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
                return await _repo.GetFilterOptionsAsync();
            });
            return Ok(data);
        }

        [HttpGet("top-cards")]
        public async Task<IActionResult> GetTopCards([FromQuery] DashboardFilterDto filters)
        {
            string cacheKey = $"top_cards_v{_topCardsCacheVersion}_{filters.FiscalYearId}_{filters.ParentId}_{filters.Lang ?? "am"}_{filters.DatePreset}_{filters.StartDate}_{filters.EndDate}_{filters.CalculationMode}";
            var data = await _cache.GetOrCreateAsync(cacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
                return await _repo.GetTopCardsAsync(filters);
            });
            return Ok(data);
        }

        [HttpGet("top-cards/settings")]
        public async Task<IActionResult> GetTopCardSettings([FromQuery] string? fiscalYearId)
        {
            var fy = string.IsNullOrWhiteSpace(fiscalYearId) ? "2019" : fiscalYearId.Trim();
            var state = await _sqliteService.GetFullSettingsStateAsync(fy);
            return Ok(state);
        }

        [HttpPost("top-cards/overrides")]
        public async Task<IActionResult> SaveTopCardOverrides([FromBody] TopCardOverridesSaveRequestDto request)
        {
            if (string.IsNullOrWhiteSpace(request.FiscalYearId))
            {
                return BadRequest("FiscalYearId is required.");
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(request.TopCardsMode))
                {
                    await _sqliteService.SetTopCardsModeAsync(request.TopCardsMode, "DepartmentAdmin");
                }

                if (request.Overrides != null && request.Overrides.Count > 0)
                {
                    await _sqliteService.SaveOverridesAsync(request.FiscalYearId, request.Overrides, "DepartmentAdmin");
                }

                InvalidateTopCardsCache();
                return Ok(new { success = true, message = "Overrides saved successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    error = ex.Message,
                    inner = ex.InnerException?.Message,
                    dbPath = _sqliteService.DatabasePath,
                    processUser = Environment.UserName,
                    appBase = AppContext.BaseDirectory
                });
            }
        }

        [HttpGet("executive-adjustments")]
        public async Task<IActionResult> GetExecutiveAdjustments([FromQuery] string? fiscalYearId)
        {
            var fy = string.IsNullOrWhiteSpace(fiscalYearId) ? "2019" : fiscalYearId.Trim();
            var state = await _sqliteService.GetExecutiveAdjustmentsStateAsync(fy);
            return Ok(state);
        }

        [HttpPost("executive-adjustments")]
        public async Task<IActionResult> SaveExecutiveAdjustments([FromBody] ExecutiveAdjustmentsSaveRequestDto request)
        {
            if (string.IsNullOrWhiteSpace(request.FiscalYearId))
            {
                return BadRequest("FiscalYearId is required.");
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(request.TopCardsMode))
                {
                    await _sqliteService.SetTopCardsModeAsync(request.TopCardsMode, "DepartmentAdmin");
                }

                if (request.TopCards != null && request.TopCards.Count > 0)
                {
                    await _sqliteService.SaveOverridesAsync(request.FiscalYearId, request.TopCards, "DepartmentAdmin");
                }

                if (request.TaxTypes != null && request.TaxTypes.Count > 0)
                {
                    await _sqliteService.SaveSlideOverridesAsync("tax_types", request.FiscalYearId, request.TaxTypes, "DepartmentAdmin");
                }

                if (request.MonthlyTrends != null && request.MonthlyTrends.Count > 0)
                {
                    await _sqliteService.SaveSlideOverridesAsync("monthly_trend", request.FiscalYearId, request.MonthlyTrends, "DepartmentAdmin");
                }

                InvalidateTopCardsCache();
                InvalidateSlidesCache();
                return Ok(new { success = true, message = "Executive adjustments saved successfully." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    success = false,
                    error = ex.Message,
                    inner = ex.InnerException?.Message,
                    dbPath = _sqliteService.DatabasePath,
                    processUser = Environment.UserName,
                    appBase = AppContext.BaseDirectory
                });
            }
        }

        [HttpPost("top-cards/mode")]
        public async Task<IActionResult> SetTopCardsMode([FromBody] SystemSettingUpdateDto request)
        {
            if (string.IsNullOrWhiteSpace(request.Mode))
            {
                return BadRequest("Mode is required.");
            }

            await _sqliteService.SetTopCardsModeAsync(request.Mode, "DepartmentAdmin");
            InvalidateTopCardsCache();
            return Ok(new { success = true, mode = request.Mode });
        }
    }  
}
