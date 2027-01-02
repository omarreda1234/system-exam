using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Exam.Controllers
{
    public partial class AdminController
    {
        private static bool _preWave17LogsCleaned = false;
        private static readonly DateTime Wave17BaselineCutoff = new DateTime(2026, 11, 30, 0, 0, 0);

        private async Task<int> ResolveWave17BaselineIdAsync(SqlConnection conn)
        {
            int minWaveId = await conn.ExecuteScalarAsync<int?>(@"
                SELECT TOP 1 Id
                FROM dbo.TrainingWaves WITH (NOLOCK)
                WHERE UPPER(LTRIM(RTRIM(WaveName))) = 'WAVE 17'
                ORDER BY Id ASC") ?? 0;

            if (!_preWave17LogsCleaned)
            {
                try
                {
                    await conn.ExecuteAsync(@"
                        DELETE FROM dbo.NominationAuditLogs
                        WHERE (@MinWaveId > 0 AND EntityType = 'Wave' AND EntityId < @MinWaveId)
                           OR ActionDate < @CutoffDate",
                        new { MinWaveId = minWaveId, CutoffDate = Wave17BaselineCutoff });
                    _preWave17LogsCleaned = true;
                }
                catch { }
            }

            return minWaveId;
        }

        private static string GetUnifiedNominationsCteSql() => @"
            WITH UnifiedNominations AS (
                -- 1. Recorded Audit Logs (Wave 17+ and CompanySession >= CutoffDate)
                SELECT
                    al.Id,
                    al.EntityType,
                    al.EntityId,
                    al.EntityName,
                    al.CompanyName,
                    al.TraineeId,
                    al.TraineeName,
                    ISNULL(NULLIF(LTRIM(RTRIM(al.TraineeCode)), ''), '--') AS TraineeCode,
                    al.TraineeRole,
                    al.BranchId,
                    ISNULL(NULLIF(LTRIM(RTRIM(al.BranchName)), ''), N'غير محدد') AS BranchName,
                    CASE WHEN al.Action IN ('Pending', 'Nominated') THEN 'Pending' ELSE al.Action END AS Action,
                    al.ActionReason,
                    al.ReplacementTraineeId,
                    al.ReplacementTraineeName,
                    al.ActionByUserId,
                    al.ActionByUserName,
                    al.ActionByUserRole,
                    CAST(al.ActionDate AS DATETIME2) AS ActionDate
                FROM dbo.NominationAuditLogs al WITH (NOLOCK)
                WHERE (al.EntityType = 'Wave' AND (@MinWaveId = 0 OR al.EntityId >= @MinWaveId))
                   OR (al.EntityType = 'CompanySession' AND al.ActionDate >= @CutoffDate)

                UNION ALL

                -- 2. Live Wave Nominations (Approved, Pending, Rejected, Replaced) in UserWaves (Wave 17+) without a matching AuditLog row
                SELECT
                    (1000000 + uw.Id) AS Id,
                    'Wave' AS EntityType,
                    uw.WaveId AS EntityId,
                    tw.WaveName AS EntityName,
                    CAST(NULL AS NVARCHAR(256)) AS CompanyName,
                    uw.UserId AS TraineeId,
                    ISNULL(NULLIF(LTRIM(RTRIM(u.FullName)), ''), u.UserName) AS TraineeName,
                    ISNULL(NULLIF(LTRIM(RTRIM(u.UserCode)), ''), '--') AS TraineeCode,
                    ISNULL((
                        SELECT TOP 1 r.Name
                        FROM dbo.AspNetUserRoles ur WITH (NOLOCK)
                        INNER JOIN dbo.AspNetRoles r WITH (NOLOCK) ON ur.RoleId = r.Id
                        WHERE ur.UserId = u.Id
                        ORDER BY CASE WHEN r.Name IN ('Pharmacist', 'Assistant') THEN 0 ELSE 1 END
                    ), 'Trainee') AS TraineeRole,
                    u.BranchId,
                    ISNULL(NULLIF(LTRIM(RTRIM(b.BranchName)), ''), N'غير محدد') AS BranchName,
                    ISNULL(NULLIF(LTRIM(RTRIM(uw.ApprovalStatus)), ''), 'Approved') AS Action,
                    uw.RejectionReason AS ActionReason,
                    uw.ReplacedWithUserId AS ReplacementTraineeId,
                    ISNULL(NULLIF(LTRIM(RTRIM(rep.FullName)), ''), rep.UserName) AS ReplacementTraineeName,
                    uw.ActionedByUserId AS ActionByUserId,
                    CASE
                        WHEN uw.ActionedByUserId IS NOT NULL THEN ISNULL(NULLIF(LTRIM(RTRIM(actor.FullName)), ''), actor.UserName)
                        WHEN ISNULL(NULLIF(LTRIM(RTRIM(uw.ApprovalStatus)), ''), 'Approved') = 'Pending' THEN N'في انتظار تأكيد مدير الفرع'
                        ELSE N'إدارة التدريب (Admin)'
                    END AS ActionByUserName,
                    CASE
                        WHEN uw.ActionedByUserId IS NOT NULL THEN ISNULL((
                            SELECT TOP 1 r2.Name
                            FROM dbo.AspNetUserRoles ur2 WITH (NOLOCK)
                            INNER JOIN dbo.AspNetRoles r2 WITH (NOLOCK) ON ur2.RoleId = r2.Id
                            WHERE ur2.UserId = uw.ActionedByUserId
                        ), 'Branch Manager')
                        WHEN ISNULL(NULLIF(LTRIM(RTRIM(uw.ApprovalStatus)), ''), 'Approved') = 'Pending' THEN 'Pending Confirmation'
                        ELSE 'System / Admin'
                    END AS ActionByUserRole,
                    COALESCE(
                        CASE WHEN uw.ActionedAt >= '1753-01-01' THEN CAST(uw.ActionedAt AS DATETIME2) END,
                        CASE WHEN uw.JoinDate >= '1753-01-01' THEN CAST(uw.JoinDate AS DATETIME2) END,
                        CASE WHEN tw.StartDate >= '1753-01-01' THEN CAST(tw.StartDate AS DATETIME2) END,
                        CAST(GETDATE() AS DATETIME2)
                    ) AS ActionDate
                FROM dbo.UserWaves uw WITH (NOLOCK)
                INNER JOIN dbo.TrainingWaves tw WITH (NOLOCK) ON uw.WaveId = tw.Id
                INNER JOIN dbo.AspNetUsers u WITH (NOLOCK) ON uw.UserId = u.Id
                LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                LEFT JOIN dbo.AspNetUsers rep WITH (NOLOCK) ON uw.ReplacedWithUserId = rep.Id
                LEFT JOIN dbo.AspNetUsers actor WITH (NOLOCK) ON uw.ActionedByUserId = actor.Id
                WHERE (@MinWaveId = 0 OR uw.WaveId >= @MinWaveId)
                  AND ISNULL(uw.IsDeactivated, 0) = 0
                  AND NOT EXISTS (
                      SELECT 1
                      FROM dbo.NominationAuditLogs al WITH (NOLOCK)
                      WHERE al.EntityType = 'Wave'
                        AND al.EntityId = uw.WaveId
                        AND al.TraineeId = uw.UserId
                        AND (
                            al.Action = ISNULL(NULLIF(LTRIM(RTRIM(uw.ApprovalStatus)), ''), 'Approved')
                            OR (ISNULL(NULLIF(LTRIM(RTRIM(uw.ApprovalStatus)), ''), 'Approved') = 'Pending' AND al.Action IN ('Pending', 'Nominated'))
                        )
                  )

                UNION ALL

                -- 3. Live Company Session Nominations in CompanySessionTrainees (>= CutoffDate) without a matching AuditLog row
                SELECT
                    (2000000 + cst.Id) AS Id,
                    'CompanySession' AS EntityType,
                    cst.SessionId AS EntityId,
                    s.SessionName AS EntityName,
                    ISNULL(c.Name, '') AS CompanyName,
                    CAST(cst.CompanyTraineeId AS NVARCHAR(128)) AS TraineeId,
                    ct.FullName AS TraineeName,
                    ISNULL(NULLIF(LTRIM(RTRIM(ct.UserCode)), ''), '--') AS TraineeCode,
                    ISNULL(NULLIF(LTRIM(RTRIM(ct.JobTitle)), ''), 'Trainee') AS TraineeRole,
                    ISNULL(bMatch.Id, u.BranchId) AS BranchId,
                    ISNULL(NULLIF(LTRIM(RTRIM(COALESCE(bMatch.BranchName, ct.BranchName))), ''), N'غير محدد') AS BranchName,
                    ISNULL(NULLIF(LTRIM(RTRIM(cst.ApprovalStatus)), ''), 'Approved') AS Action,
                    cst.RejectionReason AS ActionReason,
                    CAST(cst.ReplacedWithTraineeId AS NVARCHAR(128)) AS ReplacementTraineeId,
                    repCt.FullName AS ReplacementTraineeName,
                    cst.ActionedByUserId AS ActionByUserId,
                    CASE
                        WHEN cst.ActionedByUserId IS NOT NULL THEN ISNULL(NULLIF(LTRIM(RTRIM(actor.FullName)), ''), actor.UserName)
                        WHEN ISNULL(NULLIF(LTRIM(RTRIM(cst.ApprovalStatus)), ''), 'Approved') = 'Pending' THEN N'في انتظار تأكيد مدير الفرع'
                        ELSE ISNULL(NULLIF(LTRIM(RTRIM(cst.AssignedBy)), ''), N'إدارة التدريب (Admin)')
                    END AS ActionByUserName,
                    CASE
                        WHEN cst.ActionedByUserId IS NOT NULL THEN 'Branch Manager'
                        WHEN ISNULL(NULLIF(LTRIM(RTRIM(cst.ApprovalStatus)), ''), 'Approved') = 'Pending' THEN 'Pending Confirmation'
                        ELSE 'System / Admin'
                    END AS ActionByUserRole,
                    COALESCE(
                        CASE WHEN cst.ActionedAt >= '1753-01-01' THEN CAST(cst.ActionedAt AS DATETIME2) END,
                        CASE WHEN cst.AssignedAt >= '1753-01-01' THEN CAST(cst.AssignedAt AS DATETIME2) END,
                        CASE WHEN s.SessionDate >= '1753-01-01' THEN CAST(s.SessionDate AS DATETIME2) END,
                        CAST(GETDATE() AS DATETIME2)
                    ) AS ActionDate
                FROM dbo.CompanySessionTrainees cst WITH (NOLOCK)
                INNER JOIN dbo.CompanyTrainees ct WITH (NOLOCK) ON cst.CompanyTraineeId = ct.Id
                INNER JOIN dbo.AttendanceSessions s WITH (NOLOCK) ON cst.SessionId = s.Id
                LEFT JOIN dbo.Companies c WITH (NOLOCK) ON s.CompanyId = c.Id
                LEFT JOIN dbo.AspNetUsers u WITH (NOLOCK) ON cst.UserId = u.Id
                OUTER APPLY (
                    SELECT TOP 1 b.Id, b.BranchName
                    FROM dbo.Branches b WITH (NOLOCK)
                    WHERE (u.BranchId IS NOT NULL AND b.Id = u.BranchId)
                       OR LTRIM(RTRIM(b.BranchName)) = LTRIM(RTRIM(ct.BranchName))
                    ORDER BY CASE WHEN b.Id = u.BranchId THEN 0 ELSE 1 END
                ) bMatch
                LEFT JOIN dbo.CompanyTrainees repCt WITH (NOLOCK) ON cst.ReplacedWithTraineeId = repCt.Id
                LEFT JOIN dbo.AspNetUsers actor WITH (NOLOCK) ON cst.ActionedByUserId = actor.Id
                WHERE (s.SessionDate >= @CutoffDate OR cst.AssignedAt >= @CutoffDate)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM dbo.NominationAuditLogs al WITH (NOLOCK)
                      WHERE al.EntityType = 'CompanySession'
                        AND al.EntityId = cst.SessionId
                        AND (al.TraineeId = CAST(cst.CompanyTraineeId AS NVARCHAR(128)) OR (cst.UserId IS NOT NULL AND al.TraineeId = cst.UserId))
                        AND (
                            al.Action = ISNULL(NULLIF(LTRIM(RTRIM(cst.ApprovalStatus)), ''), 'Approved')
                            OR (ISNULL(NULLIF(LTRIM(RTRIM(cst.ApprovalStatus)), ''), 'Approved') = 'Pending' AND al.Action IN ('Pending', 'Nominated'))
                        )
                  )
            )";

        private async Task<(bool IsScoped, List<string> AllowedNames, List<int> AllowedIds, string SqlCondition)> ResolveNominationBranchScopeAsync(SqlConnection conn)
        {
            bool isBranchScoped = (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                && !User.IsInRole("Admin")
                && !User.IsInRole("HR")
                && !User.IsInRole("Human Resources");

            if (!isBranchScoped)
            {
                return (false, new List<string>(), new List<int>(), "1 = 1");
            }

            var currentUser = await _userManager.GetUserAsync(User);
            if (currentUser == null)
            {
                return (true, new List<string>(), new List<int>(), "1 = 0");
            }

            var allowedIds = new List<int>();
            if (currentUser.BranchId.HasValue && currentUser.BranchId.Value > 0)
            {
                allowedIds.Add(currentUser.BranchId.Value);
            }

            var supIds = await conn.QueryAsync<int>(
                "SELECT BranchId FROM dbo.SupervisorBranches WITH (NOLOCK) WHERE UserId = @UserId",
                new { UserId = currentUser.Id });
            allowedIds.AddRange(supIds);
            allowedIds = allowedIds.Where(id => id > 0).Distinct().ToList();

            var allowedNames = (await GetAllowedBranchNamesForUserAsync(currentUser, conn) ?? new List<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (allowedIds.Any())
            {
                var dbNames = await conn.QueryAsync<string>(
                    "SELECT BranchName FROM dbo.Branches WITH (NOLOCK) WHERE Id IN @Ids AND BranchName IS NOT NULL",
                    new { Ids = allowedIds });
                foreach (var n in dbNames)
                {
                    if (!string.IsNullOrWhiteSpace(n) && !allowedNames.Contains(n.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        allowedNames.Add(n.Trim());
                    }
                }
            }

            if (!allowedNames.Any() && !allowedIds.Any())
            {
                return (true, allowedNames, allowedIds, "1 = 0");
            }

            return (true, allowedNames, allowedIds, "(LTRIM(RTRIM(BranchName)) IN @AllowedBranchNames OR BranchId IN @AllowedBranchIds)");
        }

        [HttpGet]
        public async Task<IActionResult> NominationHistory(
            string? search,
            string? actionType,
            string? entityType,
            int? waveId,
            string? companyName,
            string? branch,
            DateTime? date,
            DateTime? fromDate,
            DateTime? toDate,
            int page = 1,
            int pageSize = 30)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            int minWaveId = await ResolveWave17BaselineIdAsync(conn);
            var branchScope = await ResolveNominationBranchScopeAsync(conn);
            string cteSql = GetUnifiedNominationsCteSql();

            // Separate Waves history vs Companies history into two distinct tabs (default: Wave)
            string activeTab = string.Equals(entityType, "CompanySession", StringComparison.OrdinalIgnoreCase)
                ? "CompanySession"
                : "Wave";

            var baseParams = new DynamicParameters();
            baseParams.Add("MinWaveId", minWaveId);
            baseParams.Add("CutoffDate", Wave17BaselineCutoff);
            baseParams.Add("ActiveTab", activeTab);
            baseParams.Add("AllowedBranchNames", branchScope.AllowedNames.Any() ? branchScope.AllowedNames : new List<string> { "__NONE__" });
            baseParams.Add("AllowedBranchIds", branchScope.AllowedIds.Any() ? branchScope.AllowedIds : new List<int> { -999999 });

            // Tab badge counts (scoped to branch manager's branch(es) if applicable)
            var tabCounts = await conn.QueryFirstOrDefaultAsync<dynamic>($@"
                {cteSql}
                SELECT 
                    ISNULL(SUM(CASE WHEN EntityType = 'Wave' THEN 1 ELSE 0 END), 0) AS WaveCount,
                    ISNULL(SUM(CASE WHEN EntityType = 'CompanySession' THEN 1 ELSE 0 END), 0) AS CompanyCount
                FROM UnifiedNominations
                WHERE {branchScope.SqlCondition}",
                baseParams);

            // 1. KPI stats scoped strictly to the active tab (Wave OR CompanySession) and allowed branches
            var stats = await conn.QueryFirstOrDefaultAsync<dynamic>($@"
                {cteSql}
                SELECT 
                    COUNT(1) AS TotalCount,
                    ISNULL(SUM(CASE WHEN Action = 'Approved' THEN 1 ELSE 0 END), 0) AS ApprovedCount,
                    ISNULL(SUM(CASE WHEN Action = 'Rejected' THEN 1 ELSE 0 END), 0) AS RejectedCount,
                    ISNULL(SUM(CASE WHEN Action = 'Replaced' THEN 1 ELSE 0 END), 0) AS ReplacedCount,
                    ISNULL(SUM(CASE WHEN Action IN ('Pending', 'Nominated') THEN 1 ELSE 0 END), 0) AS PendingCount
                FROM UnifiedNominations
                WHERE EntityType = @ActiveTab
                  AND {branchScope.SqlCondition}",
                baseParams);

            // 2. Waves list (Wave 17 and onwards) for Wave tab filter
            var waves = (await conn.QueryAsync<dynamic>(@"
                SELECT Id, WaveName
                FROM dbo.TrainingWaves WITH (NOLOCK)
                WHERE (@MinWaveId = 0 OR Id >= @MinWaveId)
                ORDER BY Id DESC",
                new { MinWaveId = minWaveId })).ToList();

            // 3. Companies list for Company tab filter
            var companies = (await conn.QueryAsync<string>($@"
                {cteSql}
                SELECT DISTINCT LTRIM(RTRIM(CompanyNameVal)) AS Name
                FROM (
                    SELECT Name AS CompanyNameVal FROM dbo.Companies WITH (NOLOCK) WHERE Name IS NOT NULL AND LTRIM(RTRIM(Name)) <> ''
                    UNION
                    SELECT CompanyName AS CompanyNameVal FROM UnifiedNominations
                    WHERE EntityType = 'CompanySession' AND CompanyName IS NOT NULL AND LTRIM(RTRIM(CompanyName)) <> '' AND {branchScope.SqlCondition}
                ) src
                ORDER BY Name",
                baseParams)).ToList();

            // 4. Branches list scoped to the active tab (and restricted to allowed branches for Branch Managers)
            List<string> branches;
            if (branchScope.IsScoped)
            {
                branches = branchScope.AllowedNames.OrderBy(b => b).ToList();
            }
            else
            {
                branches = (await conn.QueryAsync<string>($@"
                    {cteSql}
                    SELECT DISTINCT BranchName 
                    FROM UnifiedNominations
                    WHERE EntityType = @ActiveTab
                      AND BranchName IS NOT NULL AND BranchName <> ''
                    ORDER BY BranchName",
                    baseParams)).ToList();
            }

            // 5. Build dynamic query for unified nominations
            var conditions = new List<string>
            {
                "EntityType = @ActiveTab",
                branchScope.SqlCondition
            };

            var p = new DynamicParameters(baseParams);

            if (activeTab == "Wave" && waveId.HasValue && waveId.Value > 0)
            {
                conditions.Add("EntityId = @WaveId");
                p.Add("WaveId", waveId.Value);
            }

            if (activeTab == "CompanySession" && !string.IsNullOrWhiteSpace(companyName) && !companyName.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                conditions.Add("(CompanyName = @CompanyName OR EntityName LIKE @CompanyLike)");
                p.Add("CompanyName", companyName.Trim());
                p.Add("CompanyLike", $"%{companyName.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                conditions.Add("(TraineeName LIKE @Search OR TraineeCode LIKE @Search OR EntityName LIKE @Search OR CompanyName LIKE @Search OR ActionByUserName LIKE @Search OR ReplacementTraineeName LIKE @Search)");
                p.Add("Search", $"%{search.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(actionType) && actionType != "All")
            {
                if (actionType == "Pending")
                {
                    conditions.Add("Action IN ('Pending', 'Nominated')");
                }
                else
                {
                    conditions.Add("Action = @ActionType");
                    p.Add("ActionType", actionType);
                }
            }

            if (!string.IsNullOrWhiteSpace(branch) && branch != "All")
            {
                if (!branchScope.IsScoped || branchScope.AllowedNames.Any(b => string.Equals(b, branch.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    conditions.Add("LTRIM(RTRIM(BranchName)) = @Branch");
                    p.Add("Branch", branch.Trim());
                }
            }

            if (date.HasValue && date.Value.Year >= 1753)
            {
                conditions.Add("CAST(ActionDate AS DATE) = @SpecificDate");
                p.Add("SpecificDate", date.Value.Date);
            }
            else
            {
                if (fromDate.HasValue && fromDate.Value.Year >= 1753)
                {
                    conditions.Add("CAST(ActionDate AS DATE) >= @FromDate");
                    p.Add("FromDate", fromDate.Value.Date);
                }
                if (toDate.HasValue && toDate.Value.Year >= 1753)
                {
                    conditions.Add("CAST(ActionDate AS DATE) <= @ToDate");
                    p.Add("ToDate", toDate.Value.Date);
                }
            }

            string whereClause = "WHERE " + string.Join(" AND ", conditions);

            string countSql = $"{cteSql} SELECT COUNT(1) FROM UnifiedNominations {whereClause}";
            int totalFiltered = await conn.ExecuteScalarAsync<int>(countSql, p);

            int offset = Math.Max(0, (page - 1) * pageSize);
            p.Add("Offset", offset);
            p.Add("PageSize", pageSize);

            string querySql = $@"
                {cteSql}
                SELECT 
                    Id, EntityType, EntityId, EntityName, CompanyName,
                    TraineeId, TraineeName, TraineeCode, TraineeRole,
                    BranchId, BranchName, Action, ActionReason,
                    ReplacementTraineeId, ReplacementTraineeName,
                    ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                FROM UnifiedNominations
                {whereClause}
                ORDER BY CASE WHEN Action = 'Pending' THEN 0 ELSE 1 END, ActionDate DESC, Id DESC
                OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY";

            var items = (await conn.QueryAsync<dynamic>(querySql, p)).ToList();

            ViewBag.Stats = stats;
            ViewBag.WaveTabCount = (int)(tabCounts?.WaveCount ?? 0);
            ViewBag.CompanyTabCount = (int)(tabCounts?.CompanyCount ?? 0);
            ViewBag.IsBranchScoped = branchScope.IsScoped;
            ViewBag.AllowedBranches = branchScope.AllowedNames;
            ViewBag.Waves = waves;
            ViewBag.Companies = companies;
            ViewBag.Branches = branches;
            ViewBag.Search = search;
            ViewBag.ActionType = actionType ?? "All";
            ViewBag.EntityType = activeTab;
            ViewBag.WaveId = waveId ?? 0;
            ViewBag.CompanyName = companyName ?? "All";
            ViewBag.Branch = branch ?? "All";
            ViewBag.Date = date?.ToString("yyyy-MM-dd");
            ViewBag.FromDate = fromDate?.ToString("yyyy-MM-dd");
            ViewBag.ToDate = toDate?.ToString("yyyy-MM-dd");
            ViewBag.Page = page;
            ViewBag.PageSize = pageSize;
            ViewBag.TotalCount = totalFiltered;
            ViewBag.TotalPages = Math.Max(1, (int)Math.Ceiling((double)totalFiltered / pageSize));

            return View(items);
        }

        [HttpGet]
        public async Task<IActionResult> ExportNominationHistoryExcel(
            string? search,
            string? actionType,
            string? entityType,
            int? waveId,
            string? companyName,
            string? branch,
            DateTime? date,
            DateTime? fromDate,
            DateTime? toDate)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            int minWaveId = await ResolveWave17BaselineIdAsync(conn);
            var branchScope = await ResolveNominationBranchScopeAsync(conn);
            string cteSql = GetUnifiedNominationsCteSql();

            string activeTab = string.Equals(entityType, "CompanySession", StringComparison.OrdinalIgnoreCase)
                ? "CompanySession"
                : "Wave";

            var conditions = new List<string>
            {
                "EntityType = @ActiveTab",
                branchScope.SqlCondition
            };

            var p = new DynamicParameters();
            p.Add("MinWaveId", minWaveId);
            p.Add("CutoffDate", Wave17BaselineCutoff);
            p.Add("ActiveTab", activeTab);
            p.Add("AllowedBranchNames", branchScope.AllowedNames.Any() ? branchScope.AllowedNames : new List<string> { "__NONE__" });
            p.Add("AllowedBranchIds", branchScope.AllowedIds.Any() ? branchScope.AllowedIds : new List<int> { -999999 });

            if (activeTab == "Wave" && waveId.HasValue && waveId.Value > 0)
            {
                conditions.Add("EntityId = @WaveId");
                p.Add("WaveId", waveId.Value);
            }

            if (activeTab == "CompanySession" && !string.IsNullOrWhiteSpace(companyName) && !companyName.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                conditions.Add("(CompanyName = @CompanyName OR EntityName LIKE @CompanyLike)");
                p.Add("CompanyName", companyName.Trim());
                p.Add("CompanyLike", $"%{companyName.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                conditions.Add("(TraineeName LIKE @Search OR TraineeCode LIKE @Search OR EntityName LIKE @Search OR CompanyName LIKE @Search OR ActionByUserName LIKE @Search OR ReplacementTraineeName LIKE @Search)");
                p.Add("Search", $"%{search.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(actionType) && actionType != "All")
            {
                if (actionType == "Pending")
                    conditions.Add("Action IN ('Pending', 'Nominated')");
                else
                {
                    conditions.Add("Action = @ActionType");
                    p.Add("ActionType", actionType);
                }
            }

            if (!string.IsNullOrWhiteSpace(branch) && branch != "All")
            {
                if (!branchScope.IsScoped || branchScope.AllowedNames.Any(b => string.Equals(b, branch.Trim(), StringComparison.OrdinalIgnoreCase)))
                {
                    conditions.Add("LTRIM(RTRIM(BranchName)) = @Branch");
                    p.Add("Branch", branch.Trim());
                }
            }

            if (date.HasValue && date.Value.Year >= 1753)
            {
                conditions.Add("CAST(ActionDate AS DATE) = @SpecificDate");
                p.Add("SpecificDate", date.Value.Date);
            }
            else
            {
                if (fromDate.HasValue && fromDate.Value.Year >= 1753)
                {
                    conditions.Add("CAST(ActionDate AS DATE) >= @FromDate");
                    p.Add("FromDate", fromDate.Value.Date);
                }
                if (toDate.HasValue && toDate.Value.Year >= 1753)
                {
                    conditions.Add("CAST(ActionDate AS DATE) <= @ToDate");
                    p.Add("ToDate", toDate.Value.Date);
                }
            }

            string whereClause = "WHERE " + string.Join(" AND ", conditions);

            string sql = $@"
                {cteSql}
                SELECT TOP 5000
                    Id, EntityType, EntityName, CompanyName,
                    TraineeName, TraineeCode, TraineeRole,
                    BranchName, Action, ActionReason,
                    ReplacementTraineeName, ActionByUserName, ActionByUserRole, ActionDate
                FROM UnifiedNominations
                {whereClause}
                ORDER BY CASE WHEN Action = 'Pending' THEN 0 ELSE 1 END, ActionDate DESC, Id DESC";

            var rows = (await conn.QueryAsync<dynamic>(sql, p)).ToList();

            using var workbook = new XLWorkbook();
            string sheetTitle = activeTab == "Wave" ? "Waves Nomination History" : "Companies Nomination History";
            var ws = workbook.Worksheets.Add(sheetTitle);
            ws.RightToLeft = false;

            string[] headers = activeTab == "Wave"
                ? new[]
                {
                    "#", "Wave", "Trainee Name", "Code", "Role / Title", "Branch",
                    "Status / Decision", "Reason / Notes", "Replacement Trainee",
                    "Actioned By", "Actor Role", "Date & Time"
                }
                : new[]
                {
                    "#", "Company Name", "Session / Course", "Trainee Name", "Code", "Role / Title", "Branch",
                    "Status / Decision", "Reason / Notes", "Replacement Trainee",
                    "Actioned By", "Actor Role", "Date & Time"
                };

            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(1, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml(activeTab == "Wave" ? "#01443c" : "#312e81");
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            int rowIdx = 2;
            int seq = 1;
            foreach (var r in rows)
            {
                string actionDisplay = (string)r.Action switch
                {
                    "Approved" => "Approved (تم التأكيد)",
                    "Rejected" => "Rejected (مرفوض)",
                    "Replaced" => "Replaced (تم الاستبدال)",
                    "Pending" => "Pending Approval (في انتظار التأكيد)",
                    "Nominated" => "Pending Approval (مرشح)",
                    _ => (string)r.Action
                };

                int col = 1;
                ws.Cell(rowIdx, col++).SetValue(seq++);
                if (activeTab == "Wave")
                {
                    ws.Cell(rowIdx, col++).SetValue((string)(r.EntityName ?? "--"));
                }
                else
                {
                    ws.Cell(rowIdx, col++).SetValue((string)(r.CompanyName ?? "--"));
                    ws.Cell(rowIdx, col++).SetValue((string)(r.EntityName ?? "--"));
                }

                ws.Cell(rowIdx, col++).SetValue((string)(r.TraineeName ?? "--"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.TraineeCode ?? "--"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.TraineeRole ?? "--"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.BranchName ?? "--"));
                int decisionCol = col;
                ws.Cell(rowIdx, col++).SetValue(actionDisplay);
                ws.Cell(rowIdx, col++).SetValue((string)(r.ActionReason ?? "--"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.ReplacementTraineeName ?? "--"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.ActionByUserName ?? "System"));
                ws.Cell(rowIdx, col++).SetValue((string)(r.ActionByUserRole ?? "Branch Manager"));
                ws.Cell(rowIdx, col++).SetValue(((DateTime)r.ActionDate).ToString("yyyy-MM-dd HH:mm:ss"));

                if ((string)r.Action == "Approved")
                    ws.Cell(rowIdx, decisionCol).Style.Font.FontColor = XLColor.FromHtml("#16a34a");
                else if ((string)r.Action == "Rejected")
                    ws.Cell(rowIdx, decisionCol).Style.Font.FontColor = XLColor.FromHtml("#dc2626");
                else if ((string)r.Action == "Replaced")
                    ws.Cell(rowIdx, decisionCol).Style.Font.FontColor = XLColor.FromHtml("#4f46e5");
                else
                    ws.Cell(rowIdx, decisionCol).Style.Font.FontColor = XLColor.FromHtml("#d97706");

                rowIdx++;
            }

            ws.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();
            string prefix = activeTab == "Wave" ? "Waves_Nomination_History" : "Companies_Nomination_History";
            string fileName = $"{prefix}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";

            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
