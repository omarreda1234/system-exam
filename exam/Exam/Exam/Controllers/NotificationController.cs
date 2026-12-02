using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Dapper;
using Exam.Hubs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Exam.Services;
using Exam.Services.RabbitMQ;

namespace Exam.Controllers
{
    [Authorize]
    public class NotificationController : Controller
    {
        private readonly string _connectionString;
        private readonly IHubContext<NotificationHub> _hubContext;
        private readonly IN8nService? _n8nService;
        private readonly IEmailSender? _emailSender;
        private readonly IRabbitMqEmailProducer? _rabbitMqProducer;

        public NotificationController(
            IConfiguration configuration,
            IHubContext<NotificationHub> hubContext,
            IN8nService? n8nService = null,
            IEmailSender? emailSender = null,
            IRabbitMqEmailProducer? rabbitMqProducer = null)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")!;
            _hubContext = hubContext;
            _n8nService = n8nService;
            _emailSender = emailSender;
            _rabbitMqProducer = rabbitMqProducer;
        }

        private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        private List<string> CurrentUserRoles => User.Claims
            .Where(c => c.Type == ClaimTypes.Role || c.Type == "role" || c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role")
            .Select(c => c.Value)
            .ToList();

        [HttpGet]
        public async Task<IActionResult> GetHeaderNotifications()
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var userId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isAdmin = roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase));
                bool isBranchApprover = roles.Any(r => 
                    r.Equals("Branch Manager", StringComparison.OrdinalIgnoreCase) ||
                    r.Equals("BranchManager", StringComparison.OrdinalIgnoreCase) ||
                    r.Equals("Branch Supervisor", StringComparison.OrdinalIgnoreCase) ||
                    r.Equals("BranchSupervisor", StringComparison.OrdinalIgnoreCase) ||
                    r.Equals("Supervisor", StringComparison.OrdinalIgnoreCase));

                // Get user's branches (both user's primary BranchId and supervisor assigned branches)
                int? userBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = userId });

                var branchIds = new List<int>();
                if (userBranchId.HasValue && userBranchId.Value > 0)
                {
                    branchIds.Add(userBranchId.Value);
                }
                var supBranchIds = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM dbo.SupervisorBranches WITH (NOLOCK) WHERE UserId = @UserId", new { UserId = userId })).ToList();
                branchIds.AddRange(supBranchIds);
                branchIds = branchIds.Distinct().ToList();

                // 1. Unread notifications
                // Managerial notifications sent to BranchId are only shown to Branch Managers / Supervisors.
                string notifSql = @"
                    SELECT TOP 25 
                        Id, Title, Message, LinkUrl, Type, ReferenceId, IsRead, CreatedAt, BranchId
                    FROM dbo.AppNotifications
                    WHERE (UserId = @UserId 
                           OR (@IsBranchApprover = 1 AND BranchId IS NOT NULL AND (BranchId = @BranchId OR BranchId IN @BranchIds))
                           OR (RoleTarget IS NOT NULL AND RoleTarget IN @Roles))
                    ORDER BY IsRead ASC, CreatedAt DESC";

                var notifs = (await conn.QueryAsync<dynamic>(notifSql, new
                {
                    UserId = userId,
                    BranchId = userBranchId,
                    BranchIds = branchIds.Any() ? branchIds : new List<int> { -1 },
                    IsBranchApprover = isBranchApprover ? 1 : 0,
                    Roles = roles.Any() ? roles : new List<string> { "__NONE__" }
                })).ToList();

                int unreadCount = notifs.Count(n => n.IsRead == false);

                // 2. Pending wave & company nominations count
                // STRICT BUSINESS RULE: Pending approval action prompt is ONLY for Branch Managers and Supervisors!
                // Pharmacists and Admins do NOT see 'مرشحين بانتظار اعتمادك' action banner.
                int pendingWaveCount = 0;
                int pendingCompanyCount = 0;
                int approvedWaveCount = 0;
                int approvedCompanyCount = 0;

                // STRICT: Review banner & action modal are exclusively for Branch Managers and Supervisors with assigned branch(es).
                bool canReviewNominations = isBranchApprover && !isAdmin && branchIds.Any();

                if (canReviewNominations)
                {
                    // Clean any orphaned company session assignments whose parent session was deleted
                    await conn.ExecuteAsync(@"
                        DELETE cst
                        FROM dbo.CompanySessionTrainees cst
                        LEFT JOIN dbo.AttendanceSessions s ON cst.SessionId = s.Id
                        WHERE s.Id IS NULL");

                    var waveSummary = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT 
                            COUNT(DISTINCT CASE WHEN uw.ApprovalStatus = 'Pending' THEN uw.Id END) AS PendingCnt,
                            COUNT(DISTINCT CASE WHEN uw.ApprovalStatus = 'Approved' THEN uw.Id END) AS ApprovedCnt
                        FROM dbo.UserWaves uw WITH (NOLOCK)
                        JOIN AspNetUsers u WITH (NOLOCK) ON uw.UserId = u.Id
                        JOIN dbo.TrainingWaves tw WITH (NOLOCK) ON uw.WaveId = tw.Id
                        WHERE uw.ApprovalStatus IN ('Pending', 'Approved')
                          AND ISNULL(tw.IsActive, 1) = 1
                          AND (tw.EndDate IS NULL OR tw.EndDate >= CAST(GETDATE() AS DATE))
                          AND u.BranchId IN @BranchIds",
                        new { BranchIds = branchIds });

                    pendingWaveCount = (int)(waveSummary?.PendingCnt ?? 0);
                    approvedWaveCount = (int)(waveSummary?.ApprovedCnt ?? 0);

                    var companySummary = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT 
                            COUNT(DISTINCT CASE WHEN cst.ApprovalStatus = 'Pending' THEN cst.Id END) AS PendingCnt,
                            COUNT(DISTINCT CASE WHEN cst.ApprovalStatus = 'Approved' THEN cst.Id END) AS ApprovedCnt
                        FROM dbo.CompanySessionTrainees cst WITH (NOLOCK)
                        JOIN dbo.CompanyTrainees ct WITH (NOLOCK) ON cst.CompanyTraineeId = ct.Id
                        JOIN dbo.AttendanceSessions s WITH (NOLOCK) ON cst.SessionId = s.Id
                        JOIN dbo.Companies c WITH (NOLOCK) ON s.CompanyId = c.Id
                        LEFT JOIN dbo.Branches b WITH (NOLOCK) ON b.BranchName = ct.BranchName OR LTRIM(RTRIM(b.BranchName)) = LTRIM(RTRIM(ct.BranchName))
                        LEFT JOIN AspNetUsers u WITH (NOLOCK) ON cst.UserId = u.Id OR (ct.UserCode = u.UserCode AND ct.UserCode <> '--')
                        WHERE cst.ApprovalStatus IN ('Pending', 'Approved')
                          AND (s.SessionDate IS NULL OR s.SessionDate >= CAST(GETDATE() AS DATE))
                          AND (b.Id IN @BranchIds OR u.BranchId IN @BranchIds OR ct.BranchName IN (SELECT BranchName FROM dbo.Branches WITH (NOLOCK) WHERE Id IN @BranchIds))",
                        new { BranchIds = branchIds });

                    pendingCompanyCount = (int)(companySummary?.PendingCnt ?? 0);
                    approvedCompanyCount = (int)(companySummary?.ApprovedCnt ?? 0);
                }

                int totalPending = pendingWaveCount + pendingCompanyCount;
                int totalApproved = approvedWaveCount + approvedCompanyCount;

                return Json(new
                {
                    success = true,
                    unreadCount = unreadCount + (canReviewNominations ? totalPending : 0),
                    pendingNominationsCount = canReviewNominations ? totalPending : 0,
                    pendingWaveCount = canReviewNominations ? pendingWaveCount : 0,
                    pendingCompanyCount = canReviewNominations ? pendingCompanyCount : 0,
                    approvedNominationsCount = canReviewNominations ? totalApproved : 0,
                    approvedWaveCount = canReviewNominations ? approvedWaveCount : 0,
                    approvedCompanyCount = canReviewNominations ? approvedCompanyCount : 0,
                    userBranchId = userBranchId,
                    isBranchApprover = canReviewNominations,
                    isAdmin = isAdmin,
                    notifications = notifs.Select(n => new
                    {
                        id = (int)n.Id,
                        title = (string)n.Title,
                        message = (string)n.Message,
                        linkUrl = (string)n.LinkUrl,
                        type = (string)n.Type,
                        referenceId = n.ReferenceId != null ? (string)n.ReferenceId : "",
                        isRead = (bool)n.IsRead,
                        createdAt = ((DateTime)n.CreatedAt).ToString("yyyy-MM-dd HH:mm")
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> MarkAsRead(int? id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                var userId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isAdmin = roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase));
                bool isBranchApprover = roles.Any(r => r.Equals("BranchManager", StringComparison.OrdinalIgnoreCase) || r.Equals("Supervisor", StringComparison.OrdinalIgnoreCase));

                int? userBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = userId });

                var supervisorBranches = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM dbo.SupervisorBranches WHERE UserId = @UserId",
                    new { UserId = userId })).ToList();

                var branchIds = new HashSet<int>();
                if (userBranchId.HasValue && userBranchId.Value > 0) branchIds.Add(userBranchId.Value);
                foreach (var bid in supervisorBranches) branchIds.Add(bid);
                var branchList = branchIds.Any() ? branchIds.ToList() : new List<int> { -1 };

                if (id.HasValue && id.Value > 0)
                {
                    await conn.ExecuteAsync("UPDATE dbo.AppNotifications SET IsRead = 1 WHERE Id = @Id", new { Id = id.Value });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.AppNotifications 
                        SET IsRead = 1 
                        WHERE IsRead = 0 
                          AND (UserId = @UserId 
                               OR (@IsAdmin = 1 AND (RoleTarget = 'Admin' OR RoleTarget IS NULL))
                               OR (@IsBranchApprover = 1 AND BranchId IS NOT NULL AND (BranchId = @BranchId OR BranchId IN @BranchIds))
                               OR (RoleTarget IS NOT NULL AND RoleTarget IN @Roles))",
                        new {
                            UserId = userId,
                            IsAdmin = isAdmin ? 1 : 0,
                            IsBranchApprover = isBranchApprover ? 1 : 0,
                            BranchId = userBranchId,
                            BranchIds = branchList,
                            Roles = roles.Any() ? roles : new List<string> { "__NONE__" }
                        });
                }

                return Json(new { success = true, message = "تم تحديد جميع الإشعارات كمقروءة." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteNotification(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                var userId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isAdmin = roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase));
                bool isBranchApprover = roles.Any(r => r.Equals("BranchManager", StringComparison.OrdinalIgnoreCase) || r.Equals("Supervisor", StringComparison.OrdinalIgnoreCase));

                int? userBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = userId });

                var supervisorBranches = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM dbo.SupervisorBranches WHERE UserId = @UserId",
                    new { UserId = userId })).ToList();

                var branchIds = new HashSet<int>();
                if (userBranchId.HasValue && userBranchId.Value > 0) branchIds.Add(userBranchId.Value);
                foreach (var bid in supervisorBranches) branchIds.Add(bid);
                var branchList = branchIds.Any() ? branchIds.ToList() : new List<int> { -1 };

                await conn.ExecuteAsync(@"
                    DELETE FROM dbo.AppNotifications 
                    WHERE Id = @Id 
                      AND (UserId = @UserId 
                           OR (@IsAdmin = 1 AND (RoleTarget = 'Admin' OR RoleTarget IS NULL))
                           OR (@IsBranchApprover = 1 AND BranchId IS NOT NULL AND (BranchId = @BranchId OR BranchId IN @BranchIds))
                           OR (RoleTarget IS NOT NULL AND RoleTarget IN @Roles))",
                    new { 
                        Id = id, 
                        IsAdmin = isAdmin ? 1 : 0, 
                        IsBranchApprover = isBranchApprover ? 1 : 0,
                        UserId = userId, 
                        BranchId = userBranchId, 
                        BranchIds = branchList, 
                        Roles = roles.Any() ? roles : new List<string> { "__NONE__" } 
                    });

                return Json(new { success = true, message = "تم حذف الإشعار بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteAllNotifications()
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                var userId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isAdmin = roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase));
                bool isBranchApprover = roles.Any(r => r.Equals("BranchManager", StringComparison.OrdinalIgnoreCase) || r.Equals("Supervisor", StringComparison.OrdinalIgnoreCase));

                int? userBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = userId });

                var supervisorBranches = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM dbo.SupervisorBranches WHERE UserId = @UserId",
                    new { UserId = userId })).ToList();

                var branchIds = new HashSet<int>();
                if (userBranchId.HasValue && userBranchId.Value > 0) branchIds.Add(userBranchId.Value);
                foreach (var bid in supervisorBranches) branchIds.Add(bid);
                var branchList = branchIds.Any() ? branchIds.ToList() : new List<int> { -1 };

                int deleted = await conn.ExecuteAsync(@"
                    DELETE FROM dbo.AppNotifications 
                    WHERE (UserId = @UserId 
                           OR (@IsAdmin = 1 AND (RoleTarget = 'Admin' OR RoleTarget IS NULL))
                           OR (@IsBranchApprover = 1 AND BranchId IS NOT NULL AND (BranchId = @BranchId OR BranchId IN @BranchIds))
                           OR (RoleTarget IS NOT NULL AND RoleTarget IN @Roles))",
                    new { 
                        IsAdmin = isAdmin ? 1 : 0, 
                        IsBranchApprover = isBranchApprover ? 1 : 0,
                        UserId = userId, 
                        BranchId = userBranchId, 
                        BranchIds = branchList, 
                        Roles = roles.Any() ? roles : new List<string> { "__NONE__" } 
                    });

                return Json(new { success = true, count = deleted, message = "تم مسح جميع الإشعارات بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetPendingBranchNominations(int? waveId = null, string status = "all")
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var userId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isBranchApprover = roles.Any(r => 
                    r.Contains("Branch", StringComparison.OrdinalIgnoreCase) ||
                    r.Contains("Supervisor", StringComparison.OrdinalIgnoreCase) ||
                    r.Contains("Manager", StringComparison.OrdinalIgnoreCase));

                bool isAdminOrHr = roles.Contains("Admin") || roles.Contains("HR") || roles.Contains("Human Resources");

                int? userBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = userId });

                var branchIds = new List<int>();
                if (userBranchId.HasValue && userBranchId.Value > 0)
                {
                    branchIds.Add(userBranchId.Value);
                }
                var supBranches = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM dbo.SupervisorBranches WITH (NOLOCK) WHERE UserId = @UserId", new { UserId = userId })).ToList();
                branchIds.AddRange(supBranches);
                branchIds = branchIds.Distinct().ToList();

                // STRICT: Branch nomination reviews are exclusively for Branch Managers and Supervisors with assigned branch(es).
                if (!isAdminOrHr && (!isBranchApprover || !branchIds.Any()))
                {
                    return Json(new { success = true, waveNominations = new List<object>(), companyNominations = new List<object>(), totalPending = 0 });
                }

                // If Admin/HR opens without specific branch assigned, allow seeing across all branches
                if (isAdminOrHr && !branchIds.Any())
                {
                    branchIds = (await conn.QueryAsync<int>("SELECT Id FROM dbo.Branches WITH (NOLOCK)")).ToList();
                }

                string cleanStatus = (status ?? "all").Trim().ToLowerInvariant();

                // Self-heal historical EndDate year typo on Wave 2 (2026-09-11 -> 2025-09-11)
                await conn.ExecuteAsync(@"
                    UPDATE dbo.TrainingWaves
                    SET EndDate = '2025-09-11', IsActive = 0
                    WHERE WaveName = 'Wave 2'
                      AND CAST(StartDate AS DATE) = '2025-08-30'
                      AND CAST(EndDate AS DATE) = '2026-09-11'");

                // 1. Wave nominations (Strictly active & non-expired waves, ordered newest wave first)
                string sql = @"
                    SELECT 
                        uw.Id AS UserWaveId,
                        uw.UserId,
                        ISNULL(u.FullName, u.UserName) AS StudentName,
                        u.UserName,
                        ISNULL(u.UserCode, '--') AS UserCode,
                        ISNULL(u.PhoneNumber, '--') AS PhoneNumber,
                        ISNULL(u.Email, '--') AS Email,
                        u.BranchId,
                        ISNULL(b.BranchName, N'بدون فرع') AS BranchName,
                        uw.WaveId,
                        tw.WaveName,
                        tw.StartDate,
                        tw.EndDate,
                        tw.Mode,
                        ISNULL(tw.IsOnline, 0) AS IsOnline,
                        uw.ApprovalStatus,
                        uw.JoinDate
                    FROM dbo.UserWaves uw WITH (NOLOCK)
                    JOIN AspNetUsers u WITH (NOLOCK) ON uw.UserId = u.Id
                    LEFT JOIN Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                    JOIN dbo.TrainingWaves tw WITH (NOLOCK) ON uw.WaveId = tw.Id
                    WHERE (
                        (@Status = 'pending' AND uw.ApprovalStatus = 'Pending')
                        OR (@Status = 'approved' AND uw.ApprovalStatus = 'Approved')
                        OR (@Status = 'all' AND uw.ApprovalStatus IN ('Pending', 'Approved'))
                    )
                      AND (
                          (@WaveId IS NOT NULL AND uw.WaveId = @WaveId)
                          OR (
                              @WaveId IS NULL
                              AND ISNULL(tw.IsActive, 1) = 1
                              AND (tw.EndDate IS NULL OR tw.EndDate >= CAST(GETDATE() AS DATE))
                          )
                      )
                      AND (u.BranchId IN @BranchIds OR b.Id IN @BranchIds)
                    ORDER BY (CASE WHEN uw.ApprovalStatus = 'Pending' THEN 0 ELSE 1 END), tw.Id DESC, tw.StartDate DESC, b.BranchName ASC, u.FullName ASC";

                var rawWaveNominations = (await conn.QueryAsync<dynamic>(sql, new
                {
                    WaveId = waveId,
                    BranchIds = branchIds,
                    Status = cleanStatus
                })).ToList();

                // Fetch AttendanceSessions for all distinct waves to show accurate daily schedule & times
                var distinctWaveIds = rawWaveNominations.Select(x => (int)x.WaveId).Distinct().ToList();
                var sessionsByWave = new Dictionary<int, List<dynamic>>();
                if (distinctWaveIds.Any())
                {
                    var allWaveSessions = (await conn.QueryAsync<dynamic>(@"
                        SELECT WaveId, SessionDate, StartTime, EndTime, SessionName
                        FROM dbo.AttendanceSessions WITH (NOLOCK)
                        WHERE WaveId IN @WaveIds
                        ORDER BY SessionDate ASC, StartTime ASC",
                        new { WaveIds = distinctWaveIds })).ToList();

                    sessionsByWave = allWaveSessions
                        .GroupBy(s => (int)s.WaveId)
                        .ToDictionary(g => g.Key, g => g.ToList());
                }

                static string GetArabicDayName(DateTime dt) => dt.DayOfWeek switch
                {
                    DayOfWeek.Saturday => "السبت",
                    DayOfWeek.Sunday => "الأحد",
                    DayOfWeek.Monday => "الاثنين",
                    DayOfWeek.Tuesday => "الثلاثاء",
                    DayOfWeek.Wednesday => "الأربعاء",
                    DayOfWeek.Thursday => "الخميس",
                    DayOfWeek.Friday => "الجمعة",
                    _ => ""
                };

                static string FormatTime12Ar(TimeSpan ts)
                {
                    var dt = DateTime.Today.Add(ts);
                    string period = dt.Hour >= 12 ? "م" : "ص";
                    return $"{dt:hh:mm} {period}";
                }

                var waveNominations = rawWaveNominations.Select(n =>
                {
                    int wId = (int)n.WaveId;
                    DateTime? sDate = n.StartDate != null ? (DateTime?)n.StartDate : null;
                    DateTime? eDate = n.EndDate != null ? (DateTime?)n.EndDate : null;

                    string rawMode = n.Mode != null ? ((string)n.Mode).Trim() : "";
                    string modeLower = rawMode.ToLowerInvariant();
                    bool dbIsOnline = n.IsOnline != null && Convert.ToBoolean(n.IsOnline);
                    bool isHybrid = modeLower.Contains("hybrid");
                    bool isOnline = !isHybrid && (dbIsOnline || (modeLower.Contains("online") && !modeLower.Contains("offline")));

                    string modeDisplay = !string.IsNullOrWhiteSpace(rawMode)
                        ? rawMode
                        : (isOnline ? "Online" : "Offline");

                    string modeLabelAr = isHybrid
                        ? "هايبرد (أونلاين + أوفلاين)"
                        : (isOnline ? "أونلاين (Online)" : "أوفلاين - حضوري (Offline)");

                    int trainingDaysCount = 0;
                    if (sDate.HasValue && eDate.HasValue && eDate.Value.Date >= sDate.Value.Date)
                    {
                        for (var d = sDate.Value.Date; d <= eDate.Value.Date; d = d.AddDays(1))
                        {
                            if (d.DayOfWeek != DayOfWeek.Friday) trainingDaysCount++;
                        }
                    }

                    sessionsByWave.TryGetValue(wId, out var wSessions);
                    wSessions ??= new List<dynamic>();

                    var distinctTimes = wSessions
                        .Where(s => s.StartTime != null && s.EndTime != null)
                        .Select(s => $"{FormatTime12Ar((TimeSpan)s.StartTime)} - {FormatTime12Ar((TimeSpan)s.EndTime)}")
                        .Distinct()
                        .ToList();

                    string sessionTimeStr = distinctTimes.Any() ? string.Join(" / ", distinctTimes.Take(2)) : "";
                    if (trainingDaysCount == 0 && wSessions.Count > 0)
                    {
                        trainingDaysCount = wSessions.Count;
                    }

                    var sessionItems = wSessions.Take(30).Select(s =>
                    {
                        DateTime? sd = s.SessionDate != null ? (DateTime?)s.SessionDate : null;
                        string tRange = (s.StartTime != null && s.EndTime != null)
                            ? $"{FormatTime12Ar((TimeSpan)s.StartTime)} - {FormatTime12Ar((TimeSpan)s.EndTime)}"
                            : "";
                        return new
                        {
                            name = (string)(s.SessionName ?? ""),
                            date = sd.HasValue ? sd.Value.ToString("yyyy-MM-dd") : "--",
                            dayName = sd.HasValue ? GetArabicDayName(sd.Value) : "",
                            time = tRange
                        };
                    }).ToList();

                    return new
                    {
                        userWaveId = (int)n.UserWaveId,
                        userId = (string)n.UserId,
                        studentName = (string)n.StudentName,
                        userName = (string)n.UserName,
                        userCode = (string)n.UserCode,
                        phoneNumber = (string)n.PhoneNumber,
                        email = (string)n.Email,
                        branchId = (int?)n.BranchId,
                        branchName = (string)n.BranchName,
                        waveId = wId,
                        waveName = (string)n.WaveName,
                        mode = modeDisplay,
                        modeLabelAr = modeLabelAr,
                        isOnline = isOnline,
                        isHybrid = isHybrid,
                        startDate = sDate.HasValue ? sDate.Value.ToString("yyyy-MM-dd") : "--",
                        endDate = eDate.HasValue ? eDate.Value.ToString("yyyy-MM-dd") : "--",
                        startDayName = sDate.HasValue ? GetArabicDayName(sDate.Value) : "",
                        endDayName = eDate.HasValue ? GetArabicDayName(eDate.Value) : "",
                        trainingDaysCount = trainingDaysCount,
                        sessionsCount = wSessions.Count,
                        sessionTime = sessionTimeStr,
                        sessions = sessionItems,
                        approvalStatus = (string)n.ApprovalStatus,
                        joinDate = ((DateTime)n.JoinDate).ToString("yyyy-MM-dd"),
                        type = "wave"
                    };
                }).ToList();

                // 2. Company sessions nominations (Pending and/or upcoming Approved)
                string companySql = @"
                    SELECT 
                        cst.Id AS CompanySessionTraineeId,
                        cst.SessionId,
                        cst.CompanyTraineeId,
                        ct.FullName AS TraineeName,
                        ISNULL(ct.UserCode, '--') AS UserCode,
                        ISNULL(ct.JobTitle, 'Trainee') AS JobTitle,
                        ISNULL(ct.BranchName, N'بدون فرع') AS BranchName,
                        ISNULL(ct.Email, '--') AS Email,
                        ISNULL(ct.Phone, '--') AS PhoneNumber,
                        ISNULL(b.Id, u.BranchId) AS BranchId,
                        u.Id AS UserId,
                        s.SessionName,
                        s.SessionDate,
                        s.StartTime,
                        s.EndTime,
                        c.Id AS CompanyId,
                        ISNULL(c.Name, 'Company') AS CompanyName,
                        cst.ApprovalStatus,
                        cst.AssignedAt
                    FROM dbo.CompanySessionTrainees cst WITH (NOLOCK)
                    JOIN dbo.CompanyTrainees ct WITH (NOLOCK) ON cst.CompanyTraineeId = ct.Id
                    LEFT JOIN AspNetUsers u WITH (NOLOCK) ON cst.UserId = u.Id OR (ct.UserCode = u.UserCode AND ct.UserCode <> '--')
                    LEFT JOIN dbo.Branches b WITH (NOLOCK) ON b.BranchName = ct.BranchName OR LTRIM(RTRIM(b.BranchName)) = LTRIM(RTRIM(ct.BranchName)) OR b.Id = u.BranchId
                    JOIN dbo.AttendanceSessions s WITH (NOLOCK) ON cst.SessionId = s.Id
                    JOIN dbo.Companies c WITH (NOLOCK) ON s.CompanyId = c.Id
                    WHERE (
                        (@Status = 'pending' AND cst.ApprovalStatus = 'Pending' AND (s.SessionDate IS NULL OR s.SessionDate >= CAST(GETDATE() AS DATE)))
                        OR (@Status = 'approved' AND cst.ApprovalStatus = 'Approved' AND (s.SessionDate IS NULL OR s.SessionDate >= CAST(GETDATE() AS DATE)))
                        OR (@Status = 'all' AND cst.ApprovalStatus IN ('Pending', 'Approved') AND (s.SessionDate IS NULL OR s.SessionDate >= CAST(GETDATE() AS DATE)))
                    )
                      AND (b.Id IN @BranchIds OR u.BranchId IN @BranchIds OR ct.BranchName IN (SELECT BranchName FROM dbo.Branches WITH (NOLOCK) WHERE Id IN @BranchIds))
                    ORDER BY (CASE WHEN cst.ApprovalStatus = 'Pending' THEN 0 ELSE 1 END), s.SessionDate ASC, ct.FullName ASC";

                var companyNominations = (await conn.QueryAsync<dynamic>(companySql, new
                {
                    BranchIds = branchIds,
                    Status = cleanStatus
                })).Select(c => new
                {
                    companySessionTraineeId = (int)c.CompanySessionTraineeId,
                    userWaveId = (int)c.CompanySessionTraineeId, // alias for common ID
                    sessionId = (int)c.SessionId,
                    companyTraineeId = (int)c.CompanyTraineeId,
                    traineeName = (string)c.TraineeName,
                    studentName = (string)c.TraineeName,
                    userCode = (string)c.UserCode,
                    jobTitle = (string)c.JobTitle,
                    branchName = (string)c.BranchName,
                    branchId = (int?)c.BranchId,
                    userId = (string)c.UserId,
                    email = (string)c.Email,
                    phoneNumber = (string)c.PhoneNumber,
                    sessionName = (string)c.SessionName,
                    companyId = (int?)c.CompanyId,
                    companyName = (string)c.CompanyName,
                    sessionDate = c.SessionDate != null ? ((DateTime)c.SessionDate).ToString("yyyy-MM-dd") : "--",
                    sessionTime = c.StartTime != null ? $"{((TimeSpan)c.StartTime):hh\\:mm} - {((TimeSpan)c.EndTime):hh\\:mm}" : "",
                    approvalStatus = (string)c.ApprovalStatus,
                    assignedAt = ((DateTime)c.AssignedAt).ToString("yyyy-MM-dd"),
                    type = "company"
                }).ToList();

                int pendingWaves = waveNominations.Count(w => (w.approvalStatus as string)?.Equals("Pending", StringComparison.OrdinalIgnoreCase) == true);
                int pendingCompanies = companyNominations.Count(c => (c.approvalStatus as string)?.Equals("Pending", StringComparison.OrdinalIgnoreCase) == true);
                int approvedWaves = waveNominations.Count(w => (w.approvalStatus as string)?.Equals("Approved", StringComparison.OrdinalIgnoreCase) == true);
                int approvedCompanies = companyNominations.Count(c => (c.approvalStatus as string)?.Equals("Approved", StringComparison.OrdinalIgnoreCase) == true);

                return Json(new
                {
                    success = true,
                    nominations = waveNominations,
                    waveNominations = waveNominations,
                    companyNominations = companyNominations,
                    totalPending = pendingWaves + pendingCompanies,
                    pendingWaveCount = pendingWaves,
                    pendingCompanyCount = pendingCompanies,
                    approvedWaveCount = approvedWaves,
                    approvedCompanyCount = approvedCompanies
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetAvailableBranchColleagues(
            int? branchId = null, 
            int? waveId = null, 
            string? branchName = null, 
            string? excludeUserId = null, 
            string? excludeUserCode = null,
            bool allBranches = false)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                int resolvedBranchId = branchId.GetValueOrDefault();
                string resolvedBranchName = (branchName ?? "").Trim();

                if (resolvedBranchId > 0 && string.IsNullOrEmpty(resolvedBranchName))
                {
                    resolvedBranchName = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT TOP 1 BranchName FROM dbo.Branches WITH (NOLOCK) WHERE Id = @Bid", new { Bid = resolvedBranchId }) ?? "";
                }

                if (resolvedBranchId <= 0 && !string.IsNullOrEmpty(resolvedBranchName))
                {
                    resolvedBranchId = await conn.QueryFirstOrDefaultAsync<int>(
                        "SELECT TOP 1 Id FROM dbo.Branches WITH (NOLOCK) WHERE BranchName = @BName OR LTRIM(RTRIM(BranchName)) = @BName", 
                        new { BName = resolvedBranchName });
                }

                if (resolvedBranchId <= 0 && !string.IsNullOrEmpty(CurrentUserId))
                {
                    var userBranch = await conn.QueryFirstOrDefaultAsync<dynamic>(
                        @"SELECT u.BranchId, b.BranchName 
                          FROM dbo.AspNetUsers u WITH (NOLOCK) 
                          LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id 
                          WHERE u.Id = @Uid", new { Uid = CurrentUserId });
                    if (userBranch != null && userBranch.BranchId != null)
                    {
                        resolvedBranchId = (int)userBranch.BranchId;
                        if (string.IsNullOrEmpty(resolvedBranchName) && userBranch.BranchName != null)
                        {
                            resolvedBranchName = (string)userBranch.BranchName;
                        }
                    }
                }

                string sql = @"
                    SELECT 
                        u.Id,
                        ISNULL(u.FullName, u.UserName) AS FullName,
                        u.UserName,
                        ISNULL(u.UserCode, '--') AS UserCode,
                        ISNULL(r.Name, 'User') AS RoleName,
                        ISNULL(u.IsActive, 1) AS IsActive,
                        ISNULL(b.BranchName, @ResolvedBranchName) AS BranchName
                    FROM dbo.AspNetUsers u WITH (NOLOCK)
                    LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                    LEFT JOIN dbo.AspNetUserRoles ur ON u.Id = ur.UserId
                    LEFT JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id
                    WHERE (
                        @AllBranches = 1
                        OR (@ResolvedBranchId > 0 AND (u.BranchId = @ResolvedBranchId OR b.Id = @ResolvedBranchId))
                        OR (@ResolvedBranchName <> '' AND (b.BranchName = @ResolvedBranchName OR LTRIM(RTRIM(b.BranchName)) = @ResolvedBranchName))
                    )
                      AND (@ExcludeUserId IS NULL OR @ExcludeUserId = '' OR u.Id <> @ExcludeUserId)
                      AND (@ExcludeUserCode IS NULL OR @ExcludeUserCode = '' OR u.UserCode <> @ExcludeUserCode)
                      AND NOT EXISTS (
                          SELECT 1 FROM dbo.UserWaves uw WITH (NOLOCK) 
                          WHERE (@WaveId > 0 AND uw.WaveId = @WaveId)
                            AND uw.UserId = u.Id 
                            AND uw.ApprovalStatus IN ('Approved', 'Pending')
                      )
                    ORDER BY u.FullName ASC";

                var raw = await conn.QueryAsync<dynamic>(sql, new { 
                    AllBranches = allBranches ? 1 : 0,
                    ResolvedBranchId = resolvedBranchId, 
                    ResolvedBranchName = resolvedBranchName,
                    WaveId = waveId.GetValueOrDefault(),
                    ExcludeUserId = excludeUserId ?? "",
                    ExcludeUserCode = excludeUserCode ?? ""
                });

                var colleagues = raw.Select(c => {
                    var d = (IDictionary<string, object>)c;
                    string id = d.ContainsKey("Id") && d["Id"] != null ? d["Id"].ToString()! : "";
                    string fn = d.ContainsKey("FullName") && d["FullName"] != null ? d["FullName"].ToString()! : "User";
                    string uc = d.ContainsKey("UserCode") && d["UserCode"] != null ? d["UserCode"].ToString()! : "--";
                    string jt = d.ContainsKey("RoleName") && d["RoleName"] != null ? d["RoleName"].ToString()! : "User";
                    bool act = !d.ContainsKey("IsActive") || d["IsActive"] == null || Convert.ToBoolean(d["IsActive"]);
                    string bn = d.ContainsKey("BranchName") && d["BranchName"] != null ? d["BranchName"].ToString() : resolvedBranchName;
                    return new
                    {
                        id = id,
                        value = id,
                        userId = id,
                        fullName = fn,
                        userCode = uc,
                        jobTitle = jt,
                        isActive = act,
                        branchName = bn
                    };
                }).ToList();

                return Json(new { success = true, colleagues });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message, colleagues = new object[0] });
            }
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetAvailableCompanyColleagues(
            int? sessionId = null, 
            int? companyId = null, 
            string? branchName = null, 
            int? branchId = null,
            string? excludeUserId = null,
            string? excludeUserCode = null,
            bool allBranches = false)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                int resolvedBranchId = branchId.GetValueOrDefault();
                string resolvedBranchName = (branchName ?? "").Trim();

                if (resolvedBranchId > 0 && string.IsNullOrEmpty(resolvedBranchName))
                {
                    resolvedBranchName = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT TOP 1 BranchName FROM dbo.Branches WITH (NOLOCK) WHERE Id = @Bid", new { Bid = resolvedBranchId }) ?? "";
                }

                if (resolvedBranchId <= 0 && !string.IsNullOrEmpty(resolvedBranchName))
                {
                    resolvedBranchId = await conn.QueryFirstOrDefaultAsync<int>(
                        "SELECT TOP 1 Id FROM dbo.Branches WITH (NOLOCK) WHERE BranchName = @BName OR LTRIM(RTRIM(BranchName)) = @BName", 
                        new { BName = resolvedBranchName });
                }

                if (resolvedBranchId <= 0 && !string.IsNullOrEmpty(CurrentUserId))
                {
                    var userBranch = await conn.QueryFirstOrDefaultAsync<dynamic>(
                        @"SELECT u.BranchId, b.BranchName 
                          FROM dbo.AspNetUsers u WITH (NOLOCK) 
                          LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id 
                          WHERE u.Id = @Uid", new { Uid = CurrentUserId });
                    if (userBranch != null && userBranch.BranchId != null)
                    {
                        resolvedBranchId = (int)userBranch.BranchId;
                        if (string.IsNullOrEmpty(resolvedBranchName) && userBranch.BranchName != null)
                        {
                            resolvedBranchName = (string)userBranch.BranchName;
                        }
                    }
                }

                string sql = @"
                    ;WITH BranchUsers AS (
                        SELECT 
                            u.Id AS UserId,
                            ct.Id AS CompanyTraineeId,
                            COALESCE(NULLIF(u.FullName, ''), NULLIF(u.UserName, ''), NULLIF(ct.FullName, ''), N'User') AS FullName,
                            COALESCE(NULLIF(u.UserCode, ''), NULLIF(ct.UserCode, ''), N'--') AS UserCode,
                            COALESCE(NULLIF(r.Name, ''), NULLIF(ct.JobTitle, ''), N'Pharmacist') AS JobTitle,
                            COALESCE(NULLIF(b.BranchName, ''), NULLIF(ct.BranchName, ''), @ResolvedBranchName) AS BranchName,
                            ISNULL(u.IsActive, 1) AS IsActive
                        FROM dbo.AspNetUsers u WITH (NOLOCK)
                        LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                        LEFT JOIN dbo.AspNetUserRoles ur ON u.Id = ur.UserId
                        LEFT JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id
                        LEFT JOIN dbo.CompanyTrainees ct WITH (NOLOCK) ON (@CompanyId <= 0 OR ct.CompanyId = @CompanyId) AND (ct.UserCode = u.UserCode OR (ct.Email = u.Email AND ct.Email <> '--'))
                        WHERE (
                            @AllBranches = 1
                            OR (@ResolvedBranchId > 0 AND (u.BranchId = @ResolvedBranchId OR b.Id = @ResolvedBranchId))
                            OR (@ResolvedBranchName <> '' AND (b.BranchName = @ResolvedBranchName OR LTRIM(RTRIM(b.BranchName)) = @ResolvedBranchName))
                        )

                        UNION

                        SELECT 
                            CAST(NULL AS NVARCHAR(450)) AS UserId,
                            ct.Id AS CompanyTraineeId,
                            ISNULL(NULLIF(ct.FullName, ''), N'Trainee') AS FullName,
                            ISNULL(NULLIF(ct.UserCode, ''), N'--') AS UserCode,
                            ISNULL(NULLIF(ct.JobTitle, ''), N'Trainee') AS JobTitle,
                            ct.BranchName,
                            CAST(1 AS BIT) AS IsActive
                        FROM dbo.CompanyTrainees ct WITH (NOLOCK)
                        WHERE (
                            @AllBranches = 1
                            OR (@ResolvedBranchId > 0 AND ct.BranchName IN (SELECT BranchName FROM dbo.Branches WHERE Id = @ResolvedBranchId))
                            OR (@ResolvedBranchName <> '' AND (ct.BranchName = @ResolvedBranchName OR LTRIM(RTRIM(ct.BranchName)) = @ResolvedBranchName))
                        )
                        AND NOT EXISTS (
                            SELECT 1 FROM dbo.AspNetUsers u2 WITH (NOLOCK)
                            LEFT JOIN dbo.Branches b2 WITH (NOLOCK) ON u2.BranchId = b2.Id
                            WHERE (u2.UserCode = ct.UserCode OR (u2.Email = ct.Email AND ct.Email <> '--'))
                              AND (
                                  @AllBranches = 1
                                  OR (@ResolvedBranchId > 0 AND (u2.BranchId = @ResolvedBranchId OR b2.Id = @ResolvedBranchId))
                                  OR (@ResolvedBranchName <> '' AND (b2.BranchName = @ResolvedBranchName OR LTRIM(RTRIM(b2.BranchName)) = @ResolvedBranchName))
                              )
                        )
                    )
                    SELECT 
                        bu.UserId,
                        bu.CompanyTraineeId,
                        CASE 
                            WHEN bu.UserId IS NOT NULL THEN bu.UserId 
                            ELSE CAST(bu.CompanyTraineeId AS NVARCHAR(100)) 
                        END AS Value,
                        bu.FullName,
                        bu.UserCode,
                        bu.JobTitle,
                        bu.BranchName,
                        bu.IsActive
                    FROM BranchUsers bu
                    WHERE (@ExcludeUserId IS NULL OR @ExcludeUserId = '' OR bu.UserId IS NULL OR bu.UserId <> @ExcludeUserId)
                      AND (@ExcludeUserCode IS NULL OR @ExcludeUserCode = '' OR bu.UserCode <> @ExcludeUserCode)
                      AND NOT EXISTS (
                        SELECT 1 FROM dbo.CompanySessionTrainees cst WITH (NOLOCK)
                        WHERE (@SessionId > 0 AND cst.SessionId = @SessionId)
                          AND cst.ApprovalStatus IN ('Approved', 'Pending')
                          AND (
                              (bu.CompanyTraineeId IS NOT NULL AND cst.CompanyTraineeId = bu.CompanyTraineeId)
                              OR (bu.UserId IS NOT NULL AND cst.UserId = bu.UserId)
                          )
                    )
                    ORDER BY bu.FullName ASC";

                var raw = await conn.QueryAsync<dynamic>(sql, new { 
                    AllBranches = allBranches ? 1 : 0,
                    SessionId = sessionId.GetValueOrDefault(), 
                    CompanyId = companyId.GetValueOrDefault(), 
                    ResolvedBranchName = resolvedBranchName, 
                    ResolvedBranchId = resolvedBranchId,
                    ExcludeUserId = excludeUserId ?? "",
                    ExcludeUserCode = excludeUserCode ?? ""
                });
                var colleagues = raw.Select(c => {
                    var d = (IDictionary<string, object>)c;
                    string uId = d.ContainsKey("UserId") && d["UserId"] != null ? d["UserId"].ToString() : null;
                    int? cti = d.ContainsKey("CompanyTraineeId") && d["CompanyTraineeId"] != null && int.TryParse(d["CompanyTraineeId"].ToString(), out int parsed) ? parsed : (int?)null;
                    string val = d.ContainsKey("Value") && d["Value"] != null ? d["Value"].ToString() : (uId ?? cti?.ToString() ?? "");
                    string fn = d.ContainsKey("FullName") && d["FullName"] != null ? d["FullName"].ToString() : "Trainee";
                    string uc = d.ContainsKey("UserCode") && d["UserCode"] != null ? d["UserCode"].ToString() : "--";
                    string jt = d.ContainsKey("JobTitle") && d["JobTitle"] != null ? d["JobTitle"].ToString() : "Pharmacist";
                    string bn = d.ContainsKey("BranchName") && d["BranchName"] != null ? d["BranchName"].ToString() : resolvedBranchName;
                    bool act = !d.ContainsKey("IsActive") || d["IsActive"] == null || Convert.ToBoolean(d["IsActive"]);

                    return new
                    {
                        id = val,
                        value = val,
                        userId = uId,
                        companyTraineeId = cti,
                        fullName = fn,
                        userCode = uc,
                        jobTitle = jt,
                        branchName = bn,
                        isActive = act
                    };
                }).ToList();

                return Json(new { success = true, colleagues });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message, colleagues = new object[0] });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetBranchesApprovalSettings()
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                var branches = await conn.QueryAsync<dynamic>(
                    "SELECT Id, BranchName, ISNULL(BypassApproval, 0) as BypassApproval FROM Branches ORDER BY BranchName");
                return Json(new { success = true, branches });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ToggleBranchBypassApproval(int branchId, bool bypass)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await conn.ExecuteAsync(
                    "UPDATE Branches SET BypassApproval = @Bypass WHERE Id = @Id",
                    new { Bypass = bypass ? 1 : 0, Id = branchId });
                return Json(new { success = true, message = "تم تحديث إعدادات الاعتماد المباشر للفرع بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ActionNomination([FromBody] NominationActionRequest req)
        {
            if (req == null || req.UserWaveId <= 0 || string.IsNullOrEmpty(req.Action))
            {
                return Json(new { success = false, message = "بيانات الطلب غير صالحة." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var currentUserId = CurrentUserId;
                var roles = CurrentUserRoles;
                bool isAdminOrHr = roles.Contains("Admin") || roles.Contains("HR") || roles.Contains("Human Resources");
                string action = req.Action.Trim().ToLowerInvariant();
                string nomType = (req.Type ?? "wave").ToLowerInvariant().Trim();

                var actorUser = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT ISNULL(FullName, UserName) AS FullName FROM AspNetUsers WHERE Id = @Id", new { Id = currentUserId });
                string actorName = (string)(actorUser?.FullName ?? User.Identity?.Name ?? "مدير الفرع");
                string actorRole = roles.FirstOrDefault(r => r.Contains("Branch") || r.Contains("Supervisor") || r.Contains("Admin")) ?? "Branch Manager";

                // ----------------------------------------------------
                // 1. Handling Company Session Trainee Nominations
                // ----------------------------------------------------
                if (nomType == "company")
                {
                    var cNomination = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT cst.Id, cst.SessionId, cst.CompanyTraineeId, cst.ApprovalStatus, ct.FullName AS TraineeName,
                               ct.Email, ct.Phone, ISNULL(ct.UserCode, '--') AS UserCode, ISNULL(ct.JobTitle, 'Trainee') AS JobTitle,
                               ct.BranchName, ISNULL(b.Id, u.BranchId) AS BranchId, s.SessionName, s.SessionDate, s.StartTime, s.EndTime,
                               c.Name AS CompanyName, s.CompanyId, cst.UserId
                        FROM dbo.CompanySessionTrainees cst
                        JOIN dbo.CompanyTrainees ct ON cst.CompanyTraineeId = ct.Id
                        LEFT JOIN AspNetUsers u ON cst.UserId = u.Id OR (ct.UserCode = u.UserCode AND ct.UserCode <> '--')
                        LEFT JOIN dbo.Branches b ON b.BranchName = ct.BranchName OR LTRIM(RTRIM(b.BranchName)) = LTRIM(RTRIM(ct.BranchName)) OR b.Id = u.BranchId
                        JOIN dbo.AttendanceSessions s ON cst.SessionId = s.Id
                        LEFT JOIN dbo.Companies c ON s.CompanyId = c.Id
                        WHERE cst.Id = @Id", new { Id = req.UserWaveId });

                    if (cNomination == null)
                    {
                        return Json(new { success = false, message = "لم يتم العثور على سجل متدرب الشركة." });
                    }

                    if (!isAdminOrHr)
                    {
                        var allowedBranchIds = new List<int>();
                        int? uBranch = await conn.QueryFirstOrDefaultAsync<int?>("SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = currentUserId });
                        if (uBranch.HasValue && uBranch.Value > 0) allowedBranchIds.Add(uBranch.Value);
                        var sBranches = await conn.QueryAsync<int>("SELECT BranchId FROM dbo.SupervisorBranches WHERE UserId = @UserId", new { UserId = currentUserId });
                        allowedBranchIds.AddRange(sBranches);
                        allowedBranchIds = allowedBranchIds.Distinct().ToList();

                        int? nomineeBranchId = (int?)cNomination.BranchId;
                        if (nomineeBranchId.HasValue && !allowedBranchIds.Contains(nomineeBranchId.Value))
                        {
                            return Json(new { success = false, message = "ليس لديك صلاحية اعتماد أو استبدال متدربي هذا الفرع." });
                        }
                    }

                    if (action == "accept" || action == "approve")
                    {
                        await conn.ExecuteAsync(@"
                            UPDATE dbo.CompanySessionTrainees 
                            SET ApprovalStatus = 'Approved',
                                ActionedByUserId = @ActionedBy,
                                ActionedAt = GETDATE()
                            WHERE Id = @Id",
                            new { Id = req.UserWaveId, ActionedBy = currentUserId });

                        // Log to NominationAuditLogs
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.NominationAuditLogs (
                                EntityType, EntityId, EntityName, CompanyName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                                BranchId, BranchName, Action, ActionReason, ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                            ) VALUES (
                                'CompanySession', @EntityId, @EntityName, @CompanyName, @TraineeId, @TraineeName, @TraineeCode, @TraineeRole,
                                @BranchId, @BranchName, 'Approved', NULL, @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                            )", new {
                                EntityId = (int)cNomination.SessionId,
                                EntityName = (string)cNomination.SessionName,
                                CompanyName = (string)(cNomination.CompanyName ?? ""),
                                TraineeId = cNomination.CompanyTraineeId.ToString(),
                                TraineeName = (string)cNomination.TraineeName,
                                TraineeCode = (string)(cNomination.UserCode ?? "--"),
                                TraineeRole = (string)(cNomination.JobTitle ?? "Trainee"),
                                BranchId = (int?)cNomination.BranchId,
                                BranchName = (string)(cNomination.BranchName ?? "الفرع"),
                                ActionByUserId = currentUserId,
                                ActionByUserName = actorName,
                                ActionByUserRole = actorRole
                            });

                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                            VALUES ('Admin', N'اعتماد حضور متدرب شركة ✅', CONCAT(N'قام مدير فرع ', @BranchName, N' باعتماد حضور: ', @TraineeName, N' لسيشن: ', @SessionName), CONCAT('/Attendance/ManageSessions?companyId=', @CompanyId), 'CompanySessionApproved', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                            new {
                                TraineeName = (string)cNomination.TraineeName,
                                BranchName = (string)(cNomination.BranchName ?? "الفرع"),
                                SessionName = (string)cNomination.SessionName,
                                CompanyId = (int?)cNomination.CompanyId,
                                Id = req.UserWaveId
                            });

                        await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات تدريب الشركة.");

                        // Dispatch email to trainee upon approval
                        DispatchCompanySessionApprovalEmail((string)(cNomination.Email ?? ""), (string)cNomination.TraineeName, cNomination);

                        return Json(new { success = true, message = $"تم اعتماد المتدرب {cNomination.TraineeName} لحضور السيشن بنجاح." });
                    }
                    else if (action == "reject")
                    {
                        if (string.IsNullOrWhiteSpace(req.Reason))
                        {
                            return Json(new { success = false, message = "يرجى كتابة سبب الرفض لتوضيحه للإدارة." });
                        }

                        await conn.ExecuteAsync(@"
                            UPDATE dbo.CompanySessionTrainees 
                            SET ApprovalStatus = 'Rejected',
                                RejectionReason = @Reason,
                                ActionedByUserId = @ActionedBy,
                                ActionedAt = GETDATE()
                            WHERE Id = @Id",
                            new { Id = req.UserWaveId, Reason = req.Reason.Trim(), ActionedBy = currentUserId });

                        // Log to NominationAuditLogs
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.NominationAuditLogs (
                                EntityType, EntityId, EntityName, CompanyName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                                BranchId, BranchName, Action, ActionReason, ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                            ) VALUES (
                                'CompanySession', @EntityId, @EntityName, @CompanyName, @TraineeId, @TraineeName, @TraineeCode, @TraineeRole,
                                @BranchId, @BranchName, 'Rejected', @Reason, @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                            )", new {
                                EntityId = (int)cNomination.SessionId,
                                EntityName = (string)cNomination.SessionName,
                                CompanyName = (string)(cNomination.CompanyName ?? ""),
                                TraineeId = cNomination.CompanyTraineeId.ToString(),
                                TraineeName = (string)cNomination.TraineeName,
                                TraineeCode = (string)(cNomination.UserCode ?? "--"),
                                TraineeRole = (string)(cNomination.JobTitle ?? "Trainee"),
                                BranchId = (int?)cNomination.BranchId,
                                BranchName = (string)(cNomination.BranchName ?? "الفرع"),
                                Reason = req.Reason.Trim(),
                                ActionByUserId = currentUserId,
                                ActionByUserName = actorName,
                                ActionByUserRole = actorRole
                            });

                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                            VALUES ('Admin', N'اعتذار/رفض متدرب شركة ❌', CONCAT(N'قام مدير فرع ', @BranchName, N' برفض حضور: ', @TraineeName, N' لسيشن: ', @SessionName, N'. السبب: ', @Reason), CONCAT('/Attendance/ManageSessions?companyId=', @CompanyId), 'CompanySessionRejected', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                            new {
                                TraineeName = (string)cNomination.TraineeName,
                                BranchName = (string)(cNomination.BranchName ?? "الفرع"),
                                SessionName = (string)cNomination.SessionName,
                                Reason = req.Reason.Trim(),
                                CompanyId = (int?)cNomination.CompanyId,
                                Id = req.UserWaveId
                            });

                        await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات تدريب الشركة.");
                        return Json(new { success = true, message = $"تم تسجيل اعتذار حضور المتدرب {cNomination.TraineeName} مع توضيح السبب." });
                    }
                    else if (action == "replace")
                    {
                        var allKeys = (req.ReplacementUserIds ?? new List<string>())
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .Distinct()
                            .ToList();

                        if (!allKeys.Any() && !string.IsNullOrWhiteSpace(req.ReplacementUserId))
                        {
                            allKeys.Add(req.ReplacementUserId);
                        }
                        if (!allKeys.Any() && req.ReplacementTraineeId.HasValue && req.ReplacementTraineeId.Value > 0)
                        {
                            allKeys.Add(req.ReplacementTraineeId.Value.ToString());
                        }

                        if (!allKeys.Any())
                        {
                            return Json(new { success = false, message = "يرجى اختيار زميل بديل واحد على الأقل من الفرع." });
                        }

                        int compId = (int)(cNomination.CompanyId ?? 0);
                        string branchName = (string)(cNomination.BranchName ?? "الفرع");
                        var addedNames = new List<string>();

                        async Task<(int? ctId, string? uId, string name, string code, string email, string phone)> ResolveCandidate(string key)
                        {
                            if (int.TryParse(key, out int ctNum))
                            {
                                var ct = await conn.QueryFirstOrDefaultAsync<dynamic>(
                                    "SELECT Id, FullName, UserCode, Email, Phone FROM CompanyTrainees WHERE Id = @Id", new { Id = ctNum });
                                if (ct != null)
                                {
                                    return (ctNum, null, (string)ct.FullName, (string)(ct.UserCode ?? ctNum.ToString()), (string)(ct.Email ?? "--"), (string)(ct.Phone ?? "--"));
                                }
                            }

                            var u = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                                SELECT u.Id, u.FullName, u.UserName, u.UserCode, u.Email, u.PhoneNumber,
                                       (SELECT TOP 1 r.Name FROM dbo.AspNetUserRoles ur JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id WHERE ur.UserId = u.Id) AS RoleName,
                                       b.BranchName, b.Id AS BranchId
                                FROM AspNetUsers u WITH (NOLOCK)
                                LEFT JOIN Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                                WHERE u.Id = @UserId", new { UserId = key });

                            if (u != null)
                            {
                                string uFn = !string.IsNullOrWhiteSpace((string)u.FullName) ? (string)u.FullName : (string)u.UserName;
                                string uCode = (string)(u.UserCode ?? "--");
                                string uEmail = (string)(u.Email ?? "--");
                                string uPhone = (string)(u.PhoneNumber ?? "--");
                                string uBranch = (string)(u.BranchName ?? branchName);

                                var existingCt = await conn.QueryFirstOrDefaultAsync<int?>(@"
                                    SELECT TOP 1 Id FROM CompanyTrainees 
                                    WHERE CompanyId = @CompanyId AND ((UserCode = @Code AND UserCode <> '--') OR (Email = @Email AND Email <> '--'))",
                                    new { CompanyId = compId, Code = uCode, Email = uEmail });

                                int ctIdResult;
                                if (existingCt.HasValue)
                                {
                                    ctIdResult = existingCt.Value;
                                }
                                else
                                {
                                    ctIdResult = await conn.QueryFirstOrDefaultAsync<int>(@"
                                        INSERT INTO CompanyTrainees (CompanyId, FullName, UserCode, JobTitle, BranchName, Email, Phone, CreatedAt)
                                        VALUES (@CompanyId, @FullName, @UserCode, @JobTitle, @BranchName, @Email, @Phone, GETDATE());
                                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                                        new {
                                            CompanyId = compId,
                                            FullName = uFn,
                                            UserCode = uCode,
                                            JobTitle = (string)(u.RoleName ?? "Pharmacist"),
                                            BranchName = uBranch,
                                            Email = uEmail,
                                            Phone = uPhone
                                        });
                                }

                                return (ctIdResult, (string)u.Id, uFn, uCode, uEmail, uPhone);
                            }

                            return (null, null, "Unknown", "--", "--", "--");
                        }

                        // 1. First Colleague (Direct Replacement)
                        var firstColleague = await ResolveCandidate(allKeys[0]);
                        if (string.IsNullOrWhiteSpace(firstColleague.name) || firstColleague.name == "Unknown")
                        {
                            return Json(new { success = false, message = "بيانات الزميل البديل الأول غير صالحة." });
                        }

                        addedNames.Add(firstColleague.name);

                        // Mark old as Replaced
                        await conn.ExecuteAsync(@"
                            UPDATE dbo.CompanySessionTrainees 
                            SET ApprovalStatus = 'Replaced',
                                ReplacedWithTraineeId = @ReplacementId,
                                ActionedByUserId = @ActionedBy,
                                ActionedAt = GETDATE()
                            WHERE Id = @Id",
                            new { Id = req.UserWaveId, ReplacementId = firstColleague.ctId, ActionedBy = currentUserId });

                        // Insert new as Approved
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.CompanySessionTrainees (SessionId, CompanyTraineeId, UserId, AssignedAt, AssignedBy, ApprovalStatus, ActionedByUserId, ActionedAt)
                            VALUES (@SessionId, @TraineeId, @UserId, GETDATE(), @ActionedBy, 'Approved', @ActionedBy, GETDATE())",
                            new {
                                SessionId = (int)cNomination.SessionId,
                                TraineeId = firstColleague.ctId,
                                UserId = firstColleague.uId,
                                ActionedBy = currentUserId
                            });

                        if (!string.IsNullOrWhiteSpace(firstColleague.uId))
                        {
                            await conn.ExecuteAsync(@"
                                UPDATE AspNetUsers 
                                SET IsActive = 1 
                                WHERE Id = @UserId AND (IsActive = 0 OR IsActive IS NULL)",
                                new { UserId = firstColleague.uId });

                            // In-app notification to new substitute
                            await conn.ExecuteAsync(@"
                                INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                                VALUES (@UserId, N'تم تسجيلك في تدريب شركة ✅', CONCAT(N'تم ترشيحك واعتماد حضورك لسيشن تدريب: ', @SessionName), '/Home', 'CompanySessionApproved', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                                new {
                                    UserId = firstColleague.uId,
                                    SessionName = (string)cNomination.SessionName,
                                    Id = req.UserWaveId
                                });
                        }

                        // Dispatch invitation email to substitute
                        if (!string.IsNullOrWhiteSpace(firstColleague.email) && firstColleague.email != "--")
                        {
                            DispatchCompanySessionApprovalEmail(firstColleague.email, firstColleague.name, cNomination);
                        }

                        // Courtesy in-app notification to replaced employee
                        if (cNomination.UserId != null && !string.IsNullOrWhiteSpace((string)cNomination.UserId))
                        {
                            await conn.ExecuteAsync(@"
                                INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                                VALUES (@UserId, N'تحديث الحضور في تدريب شركة 🔄', CONCAT(N'تم قبول اعتذارك واستبدال حضورك في سيشن: ', @SessionName, N' بزميل بديل.'), '/Home', 'CompanySessionReplaced', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                                new {
                                    UserId = (string)cNomination.UserId,
                                    SessionName = (string)cNomination.SessionName,
                                    Id = req.UserWaveId
                                });
                        }

                        // Log to NominationAuditLogs
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.NominationAuditLogs (
                                EntityType, EntityId, EntityName, CompanyName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                                BranchId, BranchName, Action, ActionReason, ReplacementTraineeId, ReplacementTraineeName,
                                ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                            ) VALUES (
                                'CompanySession', @EntityId, @EntityName, @CompanyName, @TraineeId, @TraineeName, @TraineeCode, @TraineeRole,
                                @BranchId, @BranchName, 'Replaced', CONCAT(N'تم استبداله بـ: ', @RepName), @RepId, @RepName,
                                @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                            )", new {
                                EntityId = (int)cNomination.SessionId,
                                EntityName = (string)cNomination.SessionName,
                                CompanyName = (string)(cNomination.CompanyName ?? ""),
                                TraineeId = cNomination.CompanyTraineeId != null ? cNomination.CompanyTraineeId.ToString() : (string)(cNomination.UserId ?? ""),
                                TraineeName = (string)cNomination.TraineeName,
                                TraineeCode = (string)(cNomination.UserCode ?? "--"),
                                TraineeRole = (string)(cNomination.JobTitle ?? "Trainee"),
                                BranchId = (int?)cNomination.BranchId,
                                BranchName = branchName,
                                RepId = firstColleague.code,
                                RepName = firstColleague.name,
                                ActionByUserId = currentUserId,
                                ActionByUserName = actorName,
                                ActionByUserRole = actorRole
                            });

                        // 2. Extra Selected Colleagues
                        for (int i = 1; i < allKeys.Count; i++)
                        {
                            var extraColleague = await ResolveCandidate(allKeys[i]);
                            if (string.IsNullOrWhiteSpace(extraColleague.name) || extraColleague.name == "Unknown") continue;

                            addedNames.Add(extraColleague.name);

                            await conn.ExecuteAsync(@"
                                IF NOT EXISTS (
                                    SELECT 1 FROM dbo.CompanySessionTrainees 
                                    WHERE SessionId = @SessionId AND (CompanyTraineeId = @TraineeId OR (UserId = @UserId AND @UserId IS NOT NULL))
                                )
                                BEGIN
                                    INSERT INTO dbo.CompanySessionTrainees (SessionId, CompanyTraineeId, UserId, AssignedAt, AssignedBy, ApprovalStatus, ActionedByUserId, ActionedAt)
                                    VALUES (@SessionId, @TraineeId, @UserId, GETDATE(), @ActionedBy, 'Approved', @ActionedBy, GETDATE())
                                END",
                                new {
                                    SessionId = (int)cNomination.SessionId,
                                    TraineeId = extraColleague.ctId,
                                    UserId = extraColleague.uId,
                                    ActionedBy = currentUserId
                                });

                            if (!string.IsNullOrWhiteSpace(extraColleague.uId))
                            {
                                await conn.ExecuteAsync(@"
                                    UPDATE AspNetUsers 
                                    SET IsActive = 1 
                                    WHERE Id = @UserId AND (IsActive = 0 OR IsActive IS NULL)",
                                    new { UserId = extraColleague.uId });
                            }

                            await conn.ExecuteAsync(@"
                                INSERT INTO dbo.NominationAuditLogs (
                                    EntityType, EntityId, EntityName, CompanyName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                                    BranchId, BranchName, Action, ActionReason,
                                    ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                                ) VALUES (
                                    'CompanySession', @EntityId, @EntityName, @CompanyName, @TraineeId, @TraineeName, @TraineeCode, 'Trainee',
                                    @BranchId, @BranchName, 'Approved', CONCAT(N'مرشح بديل إضافي من الفرع مع استبدال: ', @OldTrainee),
                                    @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                                )", new {
                                    EntityId = (int)cNomination.SessionId,
                                    EntityName = (string)cNomination.SessionName,
                                    CompanyName = (string)(cNomination.CompanyName ?? ""),
                                    TraineeId = extraColleague.ctId != null ? extraColleague.ctId.ToString() : extraColleague.uId,
                                    TraineeName = extraColleague.name,
                                    TraineeCode = extraColleague.code,
                                    BranchId = (int?)cNomination.BranchId,
                                    BranchName = branchName,
                                    OldTrainee = (string)cNomination.TraineeName,
                                    ActionByUserId = currentUserId,
                                    ActionByUserName = actorName,
                                    ActionByUserRole = actorRole
                                });
                        }

                        string namesSummary = string.Join("، ", addedNames);
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                            VALUES ('Admin', N'استبدال متدرب في سيشن شركة 🔄', CONCAT(N'قام مدير فرع ', @BranchName, N' باستبدال: ', @OldTrainee, N' بـ: (', @NamesSummary, N') في سيشن: ', @SessionName), CONCAT('/Attendance/ManageSessions?companyId=', @CompanyId), 'CompanySessionReplaced', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                            new {
                                BranchName = branchName,
                                OldTrainee = (string)cNomination.TraineeName,
                                NamesSummary = namesSummary,
                                SessionName = (string)cNomination.SessionName,
                                CompanyId = (int?)cNomination.CompanyId,
                                Id = req.UserWaveId
                            });

                        await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات تدريب الشركة.");
                        return Json(new { success = true, message = $"تم استبدال {cNomination.TraineeName} واعتماد ({addedNames.Count}) زملاء بدلاء ({namesSummary}) للسيشن بنجاح." });
                    }
                }

                // ----------------------------------------------------
                // 2. Handling Wave Candidate Nominations
                // ----------------------------------------------------
                var nomination = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT uw.Id, uw.UserId, uw.WaveId, uw.ApprovalStatus, u.BranchId, ISNULL(u.FullName, u.UserName) as StudentName,
                           u.Email, u.PhoneNumber, ISNULL(u.UserCode, '--') as UserCode, b.BranchName, 
                           tw.WaveName, tw.StartDate, tw.IsOnline, tw.Mode, tw.CustomEmailSubject, tw.CustomEmailBody
                    FROM dbo.UserWaves uw
                    JOIN AspNetUsers u ON uw.UserId = u.Id
                    LEFT JOIN Branches b ON u.BranchId = b.Id
                    JOIN dbo.TrainingWaves tw ON uw.WaveId = tw.Id
                    WHERE uw.Id = @Id", new { Id = req.UserWaveId });

                if (nomination == null)
                {
                    return Json(new { success = false, message = "لم يتم العثور على سجل الترشيح." });
                }

                // Verify branch access if not Admin
                if (!isAdminOrHr)
                {
                    var allowedBranchIds = new List<int>();
                    int? uBranch = await conn.QueryFirstOrDefaultAsync<int?>("SELECT BranchId FROM AspNetUsers WHERE Id = @UserId", new { UserId = currentUserId });
                    if (uBranch.HasValue && uBranch.Value > 0) allowedBranchIds.Add(uBranch.Value);
                    var sBranches = await conn.QueryAsync<int>("SELECT BranchId FROM dbo.SupervisorBranches WHERE UserId = @UserId", new { UserId = currentUserId });
                    allowedBranchIds.AddRange(sBranches);
                    allowedBranchIds = allowedBranchIds.Distinct().ToList();

                    if (nomination.BranchId != null && !allowedBranchIds.Contains((int)nomination.BranchId))
                    {
                        return Json(new { success = false, message = "ليس لديك صلاحية اعتماد أو استبدال مرشحي هذا الفرع." });
                    }
                }

                if (action == "accept" || action == "approve")
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaves 
                        SET ApprovalStatus = 'Approved',
                            IsActive = 1,
                            ActionedByUserId = @ActionedBy,
                            ActionedAt = GETDATE()
                        WHERE Id = @Id",
                        new { Id = req.UserWaveId, ActionedBy = currentUserId });

                    // Generate user attendance records if wave has sessions
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.UserAttendance (SessionId, UserId, IsPresent, RecordedAt)
                        SELECT s.Id, @UserId, 0, GETDATE()
                        FROM dbo.AttendanceSessions s
                        WHERE s.WaveId = @WaveId
                          AND NOT EXISTS (SELECT 1 FROM dbo.UserAttendance ua WHERE ua.SessionId = s.Id AND ua.UserId = @UserId)",
                        new { UserId = (string)nomination.UserId, WaveId = (int)nomination.WaveId });

                    // Log to NominationAuditLogs
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.NominationAuditLogs (
                            EntityType, EntityId, EntityName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                            BranchId, BranchName, Action, ActionReason, ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                        ) VALUES (
                            'Wave', @WaveId, @WaveName, @UserId, @StudentName, @UserCode, 'Trainee',
                            @BranchId, @BranchName, 'Approved', NULL, @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                        )", new {
                            WaveId = (int)nomination.WaveId,
                            WaveName = (string)nomination.WaveName,
                            UserId = (string)nomination.UserId,
                            StudentName = (string)nomination.StudentName,
                            UserCode = (string)(nomination.UserCode ?? "--"),
                            BranchId = (int?)nomination.BranchId,
                            BranchName = (string)(nomination.BranchName ?? "الفرع"),
                            ActionByUserId = currentUserId,
                            ActionByUserName = actorName,
                            ActionByUserRole = actorRole
                        });

                    // Notify Admins
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES ('Admin', N'Wave Candidate Approved ✅', CONCAT(N'Branch manager approved nomination for: ', @StudentName, N' in wave: ', @WaveName), CONCAT('/Admin/WaveDetails/', @WaveId), 'WaveNominationApproved', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                        new {
                            StudentName = (string)nomination.StudentName,
                            BranchName = (string)(nomination.BranchName ?? "Branch"),
                            WaveName = (string)nomination.WaveName,
                            WaveId = (int)nomination.WaveId,
                            Id = req.UserWaveId
                        });

                    // Notify Candidate directly
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES (@UserId, N'Nomination Approved ✅', CONCAT(N'Your nomination for wave ', @WaveName, N' has been approved. Welcome aboard!'), '/Home', 'WaveNominationApproved', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                        new {
                            UserId = (string)nomination.UserId,
                            WaveName = (string)nomination.WaveName,
                            Id = req.UserWaveId
                        });

                    await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات الويف.");

                    // Dispatch confirmation email to Candidate upon Branch Manager approval
                    DispatchWaveApprovalEmail(
                        (string)(nomination.Email ?? ""),
                        (string)nomination.StudentName,
                        (string)(nomination.UserCode ?? ""),
                        (string)(nomination.PhoneNumber ?? ""),
                        (int?)nomination.BranchId,
                        (string)(nomination.BranchName ?? "الفرع"),
                        nomination);

                    return Json(new { success = true, message = $"تم اعتماد وترشيح الموظف {nomination.StudentName} بنجاح." });
                }
                else if (action == "reject")
                {
                    if (string.IsNullOrWhiteSpace(req.Reason))
                    {
                        return Json(new { success = false, message = "يرجى كتابة سبب الرفض لتوضيحه للإدارة." });
                    }

                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaves 
                        SET ApprovalStatus = 'Rejected',
                            IsActive = 0,
                            RejectionReason = @Reason,
                            ActionedByUserId = @ActionedBy,
                            ActionedAt = GETDATE()
                        WHERE Id = @Id",
                        new { Id = req.UserWaveId, Reason = req.Reason.Trim(), ActionedBy = currentUserId });

                    // Log to NominationAuditLogs
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.NominationAuditLogs (
                            EntityType, EntityId, EntityName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                            BranchId, BranchName, Action, ActionReason, ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                        ) VALUES (
                            'Wave', @WaveId, @WaveName, @UserId, @StudentName, @UserCode, 'Trainee',
                            @BranchId, @BranchName, 'Rejected', @Reason, @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                        )", new {
                            WaveId = (int)nomination.WaveId,
                            WaveName = (string)nomination.WaveName,
                            UserId = (string)nomination.UserId,
                            StudentName = (string)nomination.StudentName,
                            UserCode = (string)(nomination.UserCode ?? "--"),
                            BranchId = (int?)nomination.BranchId,
                            BranchName = (string)(nomination.BranchName ?? "الفرع"),
                            Reason = req.Reason.Trim(),
                            ActionByUserId = currentUserId,
                            ActionByUserName = actorName,
                            ActionByUserRole = actorRole
                        });

                    // Notify Admins
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES ('Admin', N'Wave Nomination Rejected ❌', CONCAT(N'Branch manager rejected candidate: ', @StudentName, N' for wave: ', @WaveName, N'. Reason: ', @Reason), CONCAT('/Admin/WaveDetails/', @WaveId), 'WaveNominationRejected', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                        new {
                            StudentName = (string)nomination.StudentName,
                            BranchName = (string)(nomination.BranchName ?? "Branch"),
                            WaveName = (string)nomination.WaveName,
                            Reason = req.Reason.Trim(),
                            WaveId = (int)nomination.WaveId,
                            Id = req.UserWaveId
                        });

                    // Notify Candidate directly
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES (@UserId, N'Nomination Update', CONCAT(N'Your nomination for wave ', @WaveName, N' was not approved: ', @Reason), '/Home', 'WaveNominationRejected', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                        new {
                            UserId = (string)nomination.UserId,
                            WaveName = (string)nomination.WaveName,
                            Reason = req.Reason.Trim(),
                            Id = req.UserWaveId
                        });

                    await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات الويف.");
                    return Json(new { success = true, message = $"تم تسجيل رفض ترشيح {nomination.StudentName} مع توضيح السبب." });
                }
                else if (action == "replace")
                {
                    var allWaveKeys = (req.ReplacementUserIds ?? new List<string>())
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct()
                        .ToList();

                    if (!allWaveKeys.Any() && !string.IsNullOrWhiteSpace(req.ReplacementUserId))
                    {
                        allWaveKeys.Add(req.ReplacementUserId);
                    }

                    if (!allWaveKeys.Any())
                    {
                        return Json(new { success = false, message = "يرجى اختيار زميل بديل واحد على الأقل من الفرع." });
                    }

                    var addedWaveNames = new List<string>();

                    // 1. First Colleague (Direct Replacement)
                    var firstUserId = allWaveKeys[0];
                    var replacementUser = await conn.QueryFirstOrDefaultAsync<dynamic>(
                        "SELECT Id, ISNULL(FullName, UserName) as FullName, ISNULL(UserCode, '--') as UserCode, Email, PhoneNumber FROM AspNetUsers WHERE Id = @Id",
                        new { Id = firstUserId });

                    if (replacementUser == null)
                    {
                        return Json(new { success = false, message = "الموظف البديل المحدد غير موجود." });
                    }

                    string firstFn = (string)replacementUser.FullName;
                    addedWaveNames.Add(firstFn);

                    // Mark old as Replaced
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaves 
                        SET ApprovalStatus = 'Replaced',
                            IsActive = 0,
                            ReplacedWithUserId = @ReplacementId,
                            ActionedByUserId = @ActionedBy,
                            ActionedAt = GETDATE()
                        WHERE Id = @Id",
                        new { Id = req.UserWaveId, ReplacementId = firstUserId, ActionedBy = currentUserId });

                    // Insert new candidate as Approved
                    int newId = await conn.QuerySingleAsync<int>(@"
                        INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive, ApprovalStatus, ActionedByUserId, ActionedAt)
                        VALUES (@UserId, @WaveId, GETDATE(), 1, 'Approved', @ActionedBy, GETDATE());
                        SELECT CAST(SCOPE_IDENTITY() AS INT);",
                        new {
                            UserId = firstUserId,
                            WaveId = (int)nomination.WaveId,
                            ActionedBy = currentUserId
                        });

                    await conn.ExecuteAsync(@"
                        UPDATE AspNetUsers 
                        SET IsActive = 1 
                        WHERE Id = @UserId AND (IsActive = 0 OR IsActive IS NULL)",
                        new { UserId = firstUserId });

                    // In-app notification to substitute
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES (@UserId, N'Nomination Approved ✅', CONCAT(N'Your nomination for wave ', @WaveName, N' has been approved as replacement. Welcome aboard!'), '/Home', 'WaveNominationApproved', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                        new {
                            UserId = firstUserId,
                            WaveName = (string)nomination.WaveName,
                            Id = newId
                        });

                    // Dispatch confirmation email to new candidate
                    var repEmail = (string)(replacementUser.Email ?? "");
                    if (!string.IsNullOrWhiteSpace(repEmail) && repEmail != "--")
                    {
                        DispatchWaveApprovalEmail(
                            repEmail,
                            firstFn,
                            (string)(replacementUser.UserCode ?? "--"),
                            (string)(replacementUser.PhoneNumber ?? "--"),
                            (int?)nomination.BranchId,
                            (string)(nomination.BranchName ?? "الفرع"),
                            nomination);
                    }

                    // Courtesy notification to replaced candidate
                    if (nomination.UserId != null && !string.IsNullOrWhiteSpace((string)nomination.UserId))
                    {
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.AppNotifications (UserId, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                            VALUES (@UserId, N'Wave Nomination Update 🔄', CONCAT(N'Your nomination for wave ', @WaveName, N' has been replaced with a colleague upon request.'), '/Home', 'WaveNominationReplaced', CAST(@Id AS NVARCHAR(50)), GETDATE())",
                            new {
                                UserId = (string)nomination.UserId,
                                WaveName = (string)nomination.WaveName,
                                Id = req.UserWaveId
                            });
                    }

                    // Generate attendance records for substitute
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.UserAttendance (SessionId, UserId, IsPresent, RecordedAt)
                        SELECT s.Id, @UserId, 0, GETDATE()
                        FROM dbo.AttendanceSessions s
                        WHERE s.WaveId = @WaveId
                          AND NOT EXISTS (SELECT 1 FROM dbo.UserAttendance ua WHERE ua.SessionId = s.Id AND ua.UserId = @UserId)",
                        new { UserId = firstUserId, WaveId = (int)nomination.WaveId });

                    // Log to NominationAuditLogs
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.NominationAuditLogs (
                            EntityType, EntityId, EntityName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                            BranchId, BranchName, Action, ActionReason, ReplacementTraineeId, ReplacementTraineeName,
                            ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                        ) VALUES (
                            'Wave', @WaveId, @WaveName, @UserId, @StudentName, @UserCode, 'Trainee',
                            @BranchId, @BranchName, 'Replaced', CONCAT(N'تم استبداله بـ: ', @RepName), @RepId, @RepName,
                            @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                        )", new {
                            WaveId = (int)nomination.WaveId,
                            WaveName = (string)nomination.WaveName,
                            UserId = (string)nomination.UserId,
                            StudentName = (string)nomination.StudentName,
                            UserCode = (string)(nomination.UserCode ?? "--"),
                            BranchId = (int?)nomination.BranchId,
                            BranchName = (string)(nomination.BranchName ?? "الفرع"),
                            RepId = (string)(replacementUser.UserCode ?? firstUserId),
                            RepName = firstFn,
                            ActionByUserId = currentUserId,
                            ActionByUserName = actorName,
                            ActionByUserRole = actorRole
                        });

                    // 2. Extra Selected Colleagues for Wave
                    for (int i = 1; i < allWaveKeys.Count; i++)
                    {
                        var extraUid = allWaveKeys[i];
                        var extraU = await conn.QueryFirstOrDefaultAsync<dynamic>(
                            "SELECT Id, ISNULL(FullName, UserName) as FullName, ISNULL(UserCode, '--') as UserCode FROM AspNetUsers WHERE Id = @Id",
                            new { Id = extraUid });
                        if (extraU == null) continue;

                        string extraFn = (string)extraU.FullName;
                        addedWaveNames.Add(extraFn);

                        await conn.ExecuteAsync(@"
                            IF NOT EXISTS (SELECT 1 FROM dbo.UserWaves WHERE UserId = @UserId AND WaveId = @WaveId)
                            BEGIN
                                INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive, ApprovalStatus, ActionedByUserId, ActionedAt)
                                VALUES (@UserId, @WaveId, GETDATE(), 1, 'Approved', @ActionedBy, GETDATE())
                            END",
                            new {
                                UserId = extraUid,
                                WaveId = (int)nomination.WaveId,
                                ActionedBy = currentUserId
                            });

                        await conn.ExecuteAsync(@"
                            UPDATE AspNetUsers 
                            SET IsActive = 1 
                            WHERE Id = @UserId AND (IsActive = 0 OR IsActive IS NULL)",
                            new { UserId = extraUid });

                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.UserAttendance (SessionId, UserId, IsPresent, RecordedAt)
                            SELECT s.Id, @UserId, 0, GETDATE()
                            FROM dbo.AttendanceSessions s
                            WHERE s.WaveId = @WaveId
                              AND NOT EXISTS (SELECT 1 FROM dbo.UserAttendance ua WHERE ua.SessionId = s.Id AND ua.UserId = @UserId)",
                            new { UserId = extraUid, WaveId = (int)nomination.WaveId });

                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.NominationAuditLogs (
                                EntityType, EntityId, EntityName, TraineeId, TraineeName, TraineeCode, TraineeRole,
                                BranchId, BranchName, Action, ActionReason,
                                ActionByUserId, ActionByUserName, ActionByUserRole, ActionDate
                            ) VALUES (
                                'Wave', @WaveId, @WaveName, @UserId, @StudentName, @UserCode, 'Trainee',
                                @BranchId, @BranchName, 'Approved', CONCAT(N'مرشح بديل إضافي من الفرع مع استبدال: ', @OldStudent),
                                @ActionByUserId, @ActionByUserName, @ActionByUserRole, GETDATE()
                            )", new {
                                WaveId = (int)nomination.WaveId,
                                WaveName = (string)nomination.WaveName,
                                UserId = extraUid,
                                StudentName = extraFn,
                                UserCode = (string)(extraU.UserCode ?? "--"),
                                BranchId = (int?)nomination.BranchId,
                                BranchName = (string)(nomination.BranchName ?? "الفرع"),
                                OldStudent = (string)nomination.StudentName,
                                ActionByUserId = currentUserId,
                                ActionByUserName = actorName,
                                ActionByUserRole = actorRole
                            });
                    }

                    // Notify Admins
                    string waveNamesSummary = string.Join("، ", addedWaveNames);
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.AppNotifications (RoleTarget, Title, Message, LinkUrl, Type, ReferenceId, CreatedAt)
                        VALUES ('Admin', N'استبدال مرشح في الويف 🔄', CONCAT(N'قام مدير فرع ', @BranchName, N' باستبدال: ', @OldStudent, N' بـ: (', @WaveNamesSummary, N') في ويف: ', @WaveName), CONCAT('/Admin/WaveDetails/', @WaveId), 'WaveNominationReplaced', CAST(@NewId AS NVARCHAR(50)), GETDATE())",
                        new {
                            BranchName = (string)(nomination.BranchName ?? "الفرع"),
                            OldStudent = (string)nomination.StudentName,
                            WaveNamesSummary = waveNamesSummary,
                            WaveName = (string)nomination.WaveName,
                            WaveId = (int)nomination.WaveId,
                            NewId = newId
                        });

                    await _hubContext.Clients.All.SendAsync("ReceiveNotification", "تم تحديث ترشيحات الويف.");
                    return Json(new { success = true, message = $"تم استبدال {nomination.StudentName} واعتماد ({addedWaveNames.Count}) زملاء بدلاء ({waveNamesSummary}) للويف بنجاح." });
                }

                return Json(new { success = false, message = "إجراء غير معروف." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ResendNominationApprovalEmail(int userWaveId, string type = "wave")
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                string nomType = (type ?? "wave").ToLowerInvariant().Trim();

                if (nomType == "company")
                {
                    var cNom = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT cst.Id, cst.SessionId, cst.CompanyTraineeId, cst.ApprovalStatus, ct.FullName AS TraineeName,
                               ct.Email, ct.Phone, ISNULL(ct.UserCode, '--') AS UserCode, ISNULL(ct.JobTitle, 'Trainee') AS JobTitle,
                               ct.BranchName, b.Id AS BranchId, s.SessionName, s.SessionDate, s.StartTime, s.EndTime,
                               c.Name AS CompanyName, s.CompanyId
                        FROM dbo.CompanySessionTrainees cst
                        JOIN dbo.CompanyTrainees ct ON cst.CompanyTraineeId = ct.Id
                        LEFT JOIN dbo.Branches b ON b.BranchName = ct.BranchName
                        JOIN dbo.AttendanceSessions s ON cst.SessionId = s.Id
                        LEFT JOIN dbo.Companies c ON s.CompanyId = c.Id
                        WHERE cst.Id = @Id", new { Id = userWaveId });

                    if (cNom == null || string.IsNullOrWhiteSpace((string)cNom.Email))
                    {
                        return Json(new { success = false, message = "لم يتم العثور على بريد المتدرب أو السجل غير موجود." });
                    }

                    DispatchCompanySessionApprovalEmail((string)cNom.Email, (string)cNom.TraineeName, cNom);
                    return Json(new { success = true, message = $"تم إعادة إرسال إيميل الاعتماد بنجاح إلى: {cNom.Email}" });
                }
                else
                {
                    var nom = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT uw.Id, uw.UserId, uw.WaveId, uw.ApprovalStatus, u.BranchId, ISNULL(u.FullName, u.UserName) as StudentName,
                               u.Email, u.PhoneNumber, ISNULL(u.UserCode, '--') as UserCode, b.BranchName, 
                               tw.WaveName, tw.StartDate, tw.IsOnline, tw.Mode, tw.CustomEmailSubject, tw.CustomEmailBody
                        FROM dbo.UserWaves uw
                        JOIN AspNetUsers u ON uw.UserId = u.Id
                        LEFT JOIN Branches b ON u.BranchId = b.Id
                        JOIN dbo.TrainingWaves tw ON uw.WaveId = tw.Id
                        WHERE uw.Id = @Id", new { Id = userWaveId });

                    if (nom == null || string.IsNullOrWhiteSpace((string)nom.Email))
                    {
                        return Json(new { success = false, message = "لم يتم العثور على بريد المتدرب أو السجل غير موجود." });
                    }

                    DispatchWaveApprovalEmail(
                        (string)nom.Email,
                        (string)nom.StudentName,
                        (string)(nom.UserCode ?? ""),
                        (string)(nom.PhoneNumber ?? ""),
                        (int?)nom.BranchId,
                        (string)(nom.BranchName ?? "الفرع"),
                        nom);

                    return Json(new { success = true, message = $"تم إعادة إرسال إيميل اعتماد الويف بنجاح إلى: {nom.Email}" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        private void DispatchWaveApprovalEmail(string candEmail, string studentName, string userCode, string? phone, int? branchId, string branchName, dynamic nomination)
        {
            if (string.IsNullOrWhiteSpace(candEmail) || !candEmail.Contains("@")) return;

            string siteUrl = "";
            try
            {
                if (Request != null && Request.Host.HasValue)
                {
                    siteUrl = $"{Request.Scheme}://{Request.Host}";
                }
            }
            catch
            {
                siteUrl = "https://academy.eltarshouby.com";
            }
            if (string.IsNullOrEmpty(siteUrl)) siteUrl = "https://academy.eltarshouby.com";

            string waveName = (string)(nomination.WaveName ?? "Training Wave");
            DateTime? startDateVal = nomination.StartDate != null ? (DateTime?)nomination.StartDate : null;
            string formattedDate = startDateVal.HasValue ? startDateVal.Value.ToString("yyyy-MM-dd hh:mm tt") : "يحدد لاحقاً";
            bool isOnline = (nomination.IsOnline == true) || (nomination.Mode != null && nomination.Mode.ToString().ToLower().Contains("online"));
            string location = isOnline ? "Online" : (!string.IsNullOrWhiteSpace((string)nomination.Mode) ? (string)nomination.Mode : "الفرع الرئيسي / Offline");
            string customSubj = (string)(nomination.CustomEmailSubject ?? "");
            string customBody = (string)(nomination.CustomEmailBody ?? "");
            int waveId = (int)nomination.WaveId;
            string userId = (string)nomination.UserId;

            _ = Task.Run(async () =>
            {
                try
                {
                    string subject = !string.IsNullOrWhiteSpace(customSubj)
                        ? customSubj.Replace("{WaveName}", waveName).Replace("{Name}", studentName).Trim()
                        : $"تهانينا! تم اعتماد تسجيلك في الدورة التدريبية: {waveName}";

                    string customBodyHtml = "";
                    if (!string.IsNullOrWhiteSpace(customBody))
                    {
                        var resolved = customBody
                            .Replace("{Name}", studentName)
                            .Replace("{WaveName}", waveName)
                            .Replace("{StartDate}", formattedDate)
                            .Replace("{Location}", location)
                            .Replace("\r\n", "<br/>")
                            .Replace("\n", "<br/>");
                        customBodyHtml = $"<div style='font-size: 14px; margin-bottom: 20px; line-height: 1.8;'>{resolved}</div>";
                    }

                    string emailHtml = EmailTemplateHelper.BuildWaveEnrollmentEmail(studentName, waveName, formattedDate, location, branchName, siteUrl);

                    // 1. Dispatch via RabbitMQ Broker if available
                    if (_rabbitMqProducer != null)
                    {
                        var rabbitMsg = new EmailNotificationMessage
                        {
                            To = candEmail.Trim(),
                            Subject = subject,
                            BodyHtml = emailHtml,
                            CandidateName = studentName,
                            UserCode = userCode,
                            BranchName = branchName,
                            SessionOrWaveName = waveName,
                            SessionDate = formattedDate,
                            EventType = "BranchManagerApproval"
                        };
                        await _rabbitMqProducer.EnqueueEmailAsync(rabbitMsg);
                    }

                    // 2. n8n Notification webhook
                    if (_n8nService != null)
                    {
                        try
                        {
                            var n8nPayload = new
                            {
                                @event = "wave_nomination_approved",
                                waveId = waveId,
                                waveName = waveName,
                                startDate = startDateVal?.ToString("yyyy-MM-dd"),
                                formattedStartDate = formattedDate,
                                location = location,
                                siteUrl = siteUrl,
                                candidates = new[]
                                {
                                    new
                                    {
                                        id = userId,
                                        fullName = studentName,
                                        userName = studentName,
                                        email = candEmail,
                                        phone = phone ?? "",
                                        branchId = branchId,
                                        branchName = branchName,
                                        subject = subject,
                                        body = $"تهانينا {studentName}! تم اعتماد ترشيحك رسمياً في {waveName}. موعد البداية: {formattedDate}. المكان: {location}."
                                    }
                                }
                            };
                            await _n8nService.TriggerWaveNominationNotificationAsync(n8nPayload);
                        }
                        catch (Exception n8nEx)
                        {
                            Console.WriteLine($"[n8n Wave Webhook Warning] {n8nEx.Message}");
                        }
                    }

                    // 3. Direct SMTP fallback if RabbitMQ producer is not registered
                    if (_rabbitMqProducer == null && _emailSender != null)
                    {
                        await _emailSender.SendEmailAsync(candEmail, subject, emailHtml);
                        Console.WriteLine($"[Email Sent] Wave approval email delivered successfully to {candEmail}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Wave Approval Email Error] {ex.Message}");
                }
            });
        }

        private void DispatchCompanySessionApprovalEmail(string trEmail, string trName, dynamic cNomination)
        {
            if (string.IsNullOrWhiteSpace(trEmail) || !trEmail.Contains("@")) return;

            string sName = (string)(cNomination.SessionName ?? "Company Training Session");
            string cName = (string)(cNomination.CompanyName ?? "");
            string sDate = cNomination.SessionDate != null ? ((DateTime)cNomination.SessionDate).ToString("yyyy-MM-dd") : "";
            string sTime = cNomination.StartTime != null ? $"{((TimeSpan)cNomination.StartTime):hh\\:mm}" : "09:00";
            string eTime = cNomination.EndTime != null ? $"{((TimeSpan)cNomination.EndTime):hh\\:mm}" : "12:00";
            string branchName = (string)(cNomination.BranchName ?? "الفرع");
            int sessionId = (int)cNomination.SessionId;
            string phone = (string)(cNomination.Phone ?? "");

            _ = Task.Run(async () =>
            {
                try
                {
                    string subject = $"تأكيد اعتماد حضور تدريب شركة: {sName} - {cName}";
                    string html = EmailTemplateHelper.BuildCompanySessionEmail(trName, sName, cName, sDate, sTime, eTime, branchName, "BranchManagerApproval");

                    // 1. Dispatch via RabbitMQ Broker
                    if (_rabbitMqProducer != null)
                    {
                        var rabbitMsg = new EmailNotificationMessage
                        {
                            To = trEmail.Trim(),
                            Subject = subject,
                            BodyHtml = html,
                            CandidateName = trName,
                            UserCode = (string)(cNomination.UserCode ?? "--"),
                            BranchName = branchName,
                            SessionOrWaveName = sName,
                            SessionDate = sDate,
                            StartTime = sTime,
                            EndTime = eTime,
                            CompanyName = cName,
                            EventType = "BranchManagerApproval"
                        };
                        await _rabbitMqProducer.EnqueueEmailAsync(rabbitMsg);
                    }

                    // 2. n8n webhook
                    if (_n8nService != null)
                    {
                        try
                        {
                            var n8nPayload = new
                            {
                                @event = "company_session_approved",
                                sessionId = sessionId,
                                sessionName = sName,
                                sessionDate = sDate,
                                companyName = cName,
                                trainees = new[]
                                {
                                    new { fullName = trName, email = trEmail, phone = phone }
                                }
                            };
                            await _n8nService.TriggerCompanySessionNotificationAsync(n8nPayload);
                        }
                        catch (Exception n8nEx)
                        {
                            Console.WriteLine($"[n8n Company Webhook Warning] {n8nEx.Message}");
                        }
                    }

                    // 3. Direct SMTP fallback if RabbitMQ producer is not registered
                    if (_rabbitMqProducer == null && _emailSender != null)
                    {
                        await _emailSender.SendEmailAsync(trEmail, subject, html);
                        Console.WriteLine($"[Email Sent] Company session approval email delivered successfully to {trEmail}");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Company Approval Email Error] {ex.Message}");
                }
            });
        }
    }

    public class NominationActionRequest
    {
        public string Type { get; set; } = "wave"; // "wave" or "company"
        public int UserWaveId { get; set; } // for wave (UserWaves.Id) OR for company (CompanySessionTrainees.Id)
        public string Action { get; set; } = "";
        public string? Reason { get; set; }
        public string? ReplacementUserId { get; set; }
        public int? ReplacementTraineeId { get; set; }
        public List<string>? ReplacementUserIds { get; set; }
        public List<int>? ReplacementTraineeIds { get; set; }
    }
}
