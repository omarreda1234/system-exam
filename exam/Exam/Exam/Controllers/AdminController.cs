using ClosedXML.Excel;
using Exam.Services;
using Exam.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Data.SqlClient;
using Dapper;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Text;
using Exam.Hubs;
using System.Data;
using Exam.DTOs;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;

namespace Exam.Controllers
{
    [Authorize]
    public partial class AdminController : Controller
    {
        private readonly IExamService _examService;
        private readonly IEmailSender _emailSender;
        private readonly Microsoft.AspNetCore.SignalR.IHubContext<Exam.Hubs.NotificationHub> _hubContext;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly RoleManager<IdentityRole> _roleManager;
        private readonly string _connectionString;
        private readonly IHubContext<ImportHub> _hub2Context;
        private readonly IAuthService _authService;
        private readonly IHomeCmsService _homeCmsService;
        private readonly Microsoft.AspNetCore.Hosting.IWebHostEnvironment _env;
        private readonly Exam.Services.RabbitMQ.IRabbitMqEmailProducer? _rabbitMqProducer;

        public AdminController(
            IExamService examService,
            IEmailSender emailSender,
            Microsoft.AspNetCore.SignalR.IHubContext<Exam.Hubs.NotificationHub> hubContext,
            Microsoft.AspNetCore.SignalR.IHubContext<Exam.Hubs.ImportHub> hub2Context,
            UserManager<ApplicationUser> userManager,
            RoleManager<IdentityRole> roleManager,
            IAuthService authService,
            IHomeCmsService homeCmsService,
            Microsoft.AspNetCore.Hosting.IWebHostEnvironment env,
            IConfiguration configuration,
            Exam.Services.RabbitMQ.IRabbitMqEmailProducer? rabbitMqProducer = null)
        {
            _examService = examService;
            _emailSender = emailSender;
            _hubContext = hubContext;
            _hub2Context = hub2Context;
            _userManager = userManager;
            _roleManager = roleManager;
            _authService = authService;
            _homeCmsService = homeCmsService;
            _env = env;
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
            _rabbitMqProducer = rabbitMqProducer;
        }

        // Shared utility actions that are always permitted if the user has any valid role
        private static readonly HashSet<string> _sharedActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "GetFilteredExams", "GetWeeklyExamsForFilter", "GetExamTypes", "GetBranches", "ToggleExamStatus",
            "Permissions", "SavePermissions", "GetPermissionsForRole",
            "ResetAdminPasswordTemp", "CheckPasswordTemp", "Roles", "AddRole", "DeleteRole",
            "SendFailEmails", "ReassignExamToStudents", "GetStudentExamReview",
            "ExportStudentsToExcel", "ExportWaveResultsToExcel",
            "MoveUserToWave", "CheckExistence", "GetUsersWithoutCertificate",
            "ImportUsersToWaveFromExcel", "UpdateTopicSchema", "SyncFromLive",
            "BranchSupervisors", "GetSupervisorBranches", "SaveSupervisorBranches",
            "EditWave", "DeleteWave", "CreateWave", "CloneWave", "AssignUsersToWave", "WaveDetails", "GetWaveUserIds", "GetUsersByWaveId", "GetWaveCardDetails", "ExportWavePersonnelExcel", "RemoveUserFromWave",
            "GetWaveEmailTemplate", "SaveWaveEmailTemplate", "SendCustomEmailToWavePersonnel", "GetQuestionBankAnalytics",
            "UpdateWaveSerialFormat", "UploadCertificatesPdfs", "UploadCertificatesOnlyExcel",
            "ResendCertificateEmail", "UpdateCertificateCode", "DeleteCertificate", "RenameWaveMode", "DeleteWaveMode",
            "SearchTrainees", "GetTrainee360Data", "Shifts", "AddShift", "EditShift", "DeleteShift", "GetShiftDetails", "GetDuplicateTimeShifts", "MergeShifts",
            "DeleteSupervisorBranches",
            "DownloadBranchUpdateTemplate", "ImportBranchUpdatesFromExcel", "DownloadBranchesTemplate", "ImportBranchesFromExcel",
            "DownloadShiftUpdateTemplate", "ImportShiftUpdatesFromExcel", "DownloadShiftsTemplate", "ImportShiftsFromExcel",
            "UpdateUserDepartment", "DownloadDepartmentUpdateTemplate", "ImportDepartmentUpdatesFromExcel", "Departments", "SaveDepartment", "DeleteDepartment",
            "GetDepartmentPersonnel", "ExportDepartmentPersonnelToExcel", "ImportUsersFromExcel", "DownloadPersonnelTemplate",
            "Quizzes", "CreateQuiz", "UpdateQuiz", "DeleteQuiz", "ToggleQuizStatus", "GetQuizQuestions", "SaveQuizQuestions", "GetQuizAttempts", "GetTopicsByCategory", "GetWaveGradingSummary", "SaveWaveScoreWeights", "RunWaveCertificationAutomation",
            "ExportNominationHistoryExcel",
            "GetAssignmentsPaged", "GetAppCategories", "SearchItems", "SearchActiveIngredients", "GetActiveIngredientList", "SaveActiveIngredientList", "UpdateActiveIngredientOption", "DeleteActiveIngredientOption", "SearchProductForms", "GetProductFormList", "SaveProductFormList", "UpdateProductFormOption", "DeleteProductFormOption", "SearchManufacturers", "GetManufacturerList", "SaveManufacturerList", "UpdateManufacturerOption", "DeleteManufacturerOption", "SearchDescriptionKeywords", "SearchItemColumnValues", "GetAssignmentDetails", "GetAssignmentQuestions", "CreateAssignment", "UpdateAssignment", "DeleteAssignment", "GetAssignmentAttempts", "SaveAssignmentAttemptFeedback", "DeleteAssignmentAttempt", "ExportAssignmentAttemptsToExcel", "GetWaveAssignmentTopicOptions", "CreateTimedAccessLink", "GetTimedAccessLinks", "RevokeTimedAccessLink", "DeleteTimedAccessLink", "GetTimedLinkTargets", "DownloadExamQuestionsTemplate", "DownloadCertificatesTemplate", "GetAssignmentRoles", "GetDuplicateCodeUsers", "MergeDuplicateCodeUsers", "GetPasswordChangeRequests", "ReviewPasswordChangeRequest", "GetWaveAssignmentsMatrix", "ExportWaveAssignmentsMatrixExcel", "GetBranchLeaderboardAndAlerts", "GetAssignmentWeaknessAnalytics", "GetPlatformUpdates"
        };

        public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
        {
            var userRoles = User.Claims
                .Where(c => c.Type == System.Security.Claims.ClaimTypes.Role || c.Type == "role" || c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role")
                .Select(c => c.Value)
                .ToList();

            if (User.IsInRole("Admin") || userRoles.Contains("Admin"))
            {
                base.OnActionExecuting(context);
                return;
            }

            var controllerName = context.RouteData.Values["controller"]?.ToString() ?? "Admin";
            var actionName = context.RouteData.Values["action"]?.ToString() ?? "Index";

            // Always allow Index (used for role-based redirect) and shared utility actions
            if (actionName.Equals("Index", StringComparison.OrdinalIgnoreCase) && controllerName.Equals("Admin", StringComparison.OrdinalIgnoreCase))
            {
                base.OnActionExecuting(context);
                return;
            }

            if (_sharedActions.Contains(actionName))
            {
                base.OnActionExecuting(context);
                return;
            }

            bool hasAccess = _examService.HasPermissionAsync(userRoles, controllerName, actionName).GetAwaiter().GetResult();
            if (!hasAccess)
            {
                context.Result = Forbid();
                return;
            }

            base.OnActionExecuting(context);
        }

        [HttpGet("Admin/UpdateTopicSchema")]
        public async Task<IActionResult> UpdateTopicSchema()
        {
            using var conn = new SqlConnection(_connectionString);
            try {
                await conn.ExecuteAsync("ALTER TABLE Topics ADD CreatedAt DATETIME DEFAULT GETDATE() WITH VALUES;");
                return Ok("Schema updated successfully.");
            } catch (Exception ex) {
                return Ok("Already updated or error: " + ex.Message);
            }
        }

        public async Task<IActionResult> Index()
        {
            if (User.IsInRole("HR") || User.IsInRole("Human Resources"))
            {
                return RedirectToAction("AllUsers");
            }
            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                return RedirectToAction("WeeklyResults");
            }
            if (User.IsInRole("SoftSkills Specialist") && !User.IsInRole("Admin"))
            {
                return RedirectToAction("Index", "SkillTracks");
            }
            var dataTask = _examService.GetDashboardDataAsync();
            var waveAnalyticsTask = FetchWaveAnalyticsAsync(0);
            var wavesListTask = _examService.GetAllWavesAsync();

            await Task.WhenAll(dataTask, waveAnalyticsTask, wavesListTask);

            var data = await dataTask;
            try {
                ViewBag.WaveAnalytics = await waveAnalyticsTask;
                ViewBag.WavesList = await wavesListTask;
            } catch { }
            return View(data);
        }

        [HttpGet]
        public async Task<IActionResult> GetBranchWeeklyTelemetry(int? examId)
        {
            using var conn = new SqlConnection(_connectionString);
            var branchWeekly = await conn.QueryAsync<Exam.DTOs.BranchWeeklyExamStatsDto>(@"
                SELECT 
                    b.Id AS BranchId,
                    b.BranchName,
                    COUNT(DISTINCT uea.UserId) AS ExamineesCount,
                    COUNT(uea.Id) AS TotalAttempts,
                    ISNULL(ROUND(AVG(CAST(uea.Score AS FLOAT)), 1), 0) AS AverageScore
                FROM UserExamAttempts uea WITH (NOLOCK)
                JOIN Exams e WITH (NOLOCK) ON uea.ExamId = e.Id AND (e.WaveId IS NULL OR e.Title LIKE 'Weekly%')
                JOIN AspNetUsers u WITH (NOLOCK) ON uea.UserId = u.Id
                JOIN Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                WHERE uea.Status IN ('Completed', 'Fail_Timeout', 'Cheating')
                  AND (@ExamId IS NULL OR @ExamId = 0 OR uea.ExamId = @ExamId)
                GROUP BY b.Id, b.BranchName
                ORDER BY ExamineesCount DESC, b.BranchName ASC", new { ExamId = examId });

            return Json(branchWeekly);
        }

        [HttpGet]
        public async Task<IActionResult> GetQuestionBankAnalytics(int? examTypeId, int? waveId)
        {
            using var conn = new SqlConnection(_connectionString);
            string sql;
            object param;

            if (waveId.HasValue && waveId.Value > 0)
            {
                sql = @"
                    SELECT 
                        LTRIM(RTRIM(Q.QuestionText)) as QuestionText,
                        ISNULL(C.CategoryName, 'Uncategorized') as CategoryName,
                        ISNULL(T.TopicName, 'General') as TopicName
                    FROM Questions Q
                    INNER JOIN ExamQuestions EQ ON EQ.QuestionId = Q.Id
                    INNER JOIN Exams E ON EQ.ExamId = E.Id
                    LEFT JOIN Categories C ON Q.CategoryId = C.Id
                    LEFT JOIN Topics T ON Q.TopicId = T.Id
                    WHERE E.WaveId = @WaveId AND Q.QuestionText IS NOT NULL AND LTRIM(RTRIM(Q.QuestionText)) <> ''";
                param = new { WaveId = waveId.Value };
            }
            else if (examTypeId.HasValue && examTypeId.Value > 0)
            {
                sql = @"
                    SELECT 
                        LTRIM(RTRIM(Q.QuestionText)) as QuestionText,
                        ISNULL(C.CategoryName, 'Uncategorized') as CategoryName,
                        ISNULL(T.TopicName, 'General') as TopicName
                    FROM Questions Q
                    LEFT JOIN Categories C ON Q.CategoryId = C.Id
                    LEFT JOIN Topics T ON Q.TopicId = T.Id
                    WHERE (C.ExamTypeId = @ExamTypeId OR Q.Id IN (
                        SELECT DISTINCT EQ.QuestionId 
                        FROM ExamQuestions EQ 
                        INNER JOIN Exams E ON EQ.ExamId = E.Id 
                        WHERE E.ExamTypeId = @ExamTypeId
                    )) AND Q.QuestionText IS NOT NULL AND LTRIM(RTRIM(Q.QuestionText)) <> ''";
                param = new { ExamTypeId = examTypeId.Value };
            }
            else
            {
                sql = @"
                    SELECT 
                        LTRIM(RTRIM(Q.QuestionText)) as QuestionText,
                        ISNULL(C.CategoryName, 'Uncategorized') as CategoryName,
                        ISNULL(T.TopicName, 'General') as TopicName
                    FROM Questions Q
                    LEFT JOIN Categories C ON Q.CategoryId = C.Id
                    LEFT JOIN Topics T ON Q.TopicId = T.Id
                    WHERE Q.QuestionText IS NOT NULL AND LTRIM(RTRIM(Q.QuestionText)) <> ''";
                param = new { };
            }

            var rawQuestions = (await conn.QueryAsync<dynamic>(sql, param)).ToList();

            var uniqueTracker = new Dictionary<string, (string Category, string Topic)>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rawQuestions)
            {
                var qText = ((string)r.QuestionText ?? "").Trim();
                if (string.IsNullOrEmpty(qText)) continue;

                var rawCat = ((string)r.CategoryName ?? "Uncategorized").Trim();
                var rawTop = ((string)r.TopicName ?? "General").Trim();

                // Category Normalization
                string normCat = rawCat;
                string cleanCat = rawCat.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
                if (cleanCat == "cosmo" || cleanCat == "cosmetics") normCat = "Cosmo";
                else if (cleanCat == "medical" || cleanCat == "medicine" || cleanCat == "med") normCat = "Medical";
                else if (cleanCat == "customerservice" || cleanCat == "customer") normCat = "Customer Service";
                else if (cleanCat == "softskills" || cleanCat == "softskill") normCat = "Soft Skills";
                else if (cleanCat == "insurance") normCat = "Insurance";
                else if (cleanCat == "branchessystem" || cleanCat == "branches") normCat = "Branches System";

                // Topic Normalization
                string normTop = rawTop;
                string cleanTop = rawTop.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
                if (cleanTop == "womenhealth" || cleanTop == "womenhealh") normTop = "Women Health";
                else if (cleanTop == "dermatology") normTop = "Dermatology";
                else if (cleanTop == "git") normTop = "GIT";
                else if (cleanTop == "pediatrics") normTop = "Pediatrics";
                else if (cleanTop == "ent") normTop = "ENT";
                else if (cleanTop == "paramedical") normTop = "Paramedical";
                else if (cleanTop == "refrigerateddrugs") normTop = "Refrigerated Drugs";
                else if (cleanTop == "influnzavaccines" || cleanTop == "influenzavaccines") normTop = "Influenza Vaccines";
                else if (cleanTop == "drugdruginteraction") normTop = "Drug-Drug Interaction";
                else if (cleanTop == "eyedisorders") normTop = "Eye Disorders";
                else if (cleanTop == "communicationskills" || cleanTop == "communicationskill") normTop = "Communication Skills";
                else if (cleanTop == "bodycare") normTop = "Bodycare";
                else if (cleanTop == "haircare") normTop = "Haircare";
                else if (cleanTop == "skincare1") normTop = "Skincare 1";
                else if (cleanTop == "skincare2") normTop = "Skincare 2";
                else if (cleanTop == "suncreen101" || cleanTop == "sunscreen101") normTop = "Sunscreen 101";
                else if (cleanTop == "bottels&nippels" || cleanTop == "bottles&nipples") normTop = "Bottles & Nipples";
                else if (cleanTop == "deoderants&antiperspirants" || cleanTop == "deodorants&antiperspirants") normTop = "Deodorants & Anti-Perspirants";
                else if (cleanTop == "demacylabsguide") normTop = "Demacy Labs Guide";
                else if (cleanTop == "wegovy") normTop = "Wegovy";
                else if (cleanTop == "wheyprotein") normTop = "Whey Protein";
                else if (cleanTop == "omega3") normTop = "Omega-3";

                if (!uniqueTracker.ContainsKey(qText))
                {
                    uniqueTracker[qText] = (normCat, normTop);
                }
            }

            var categories = new List<CategoryStatDto>();
            int totalCount = uniqueTracker.Count;

            foreach (var item in uniqueTracker.Values)
            {
                var normCat = item.Category;
                var normTop = item.Topic;

                var cat = categories.FirstOrDefault(c => c.CategoryName.Equals(normCat, StringComparison.OrdinalIgnoreCase));
                if (cat == null)
                {
                    cat = new CategoryStatDto { CategoryName = normCat, Count = 0 };
                    categories.Add(cat);
                }
                cat.Count++;

                var top = cat.Topics.FirstOrDefault(t => t.TopicName.Equals(normTop, StringComparison.OrdinalIgnoreCase));
                if (top == null)
                {
                    cat.Topics.Add(new TopicStatDto { TopicName = normTop, Count = 1 });
                }
                else
                {
                    top.Count++;
                }
            }

            categories = categories.OrderByDescending(c => c.Count).ToList();
            foreach (var c in categories)
            {
                c.Topics = c.Topics.OrderByDescending(t => t.Count).ToList();
            }

            var allTopics = categories.SelectMany(c => c.Topics.Select(t => new {
                topicName = t.TopicName,
                count = t.Count,
                categoryName = c.CategoryName
            }))
            .GroupBy(t => t.topicName)
            .Select(g => new {
                topicName = g.Key,
                count = g.Sum(x => x.count),
                categoryName = g.First().categoryName
            })
            .OrderByDescending(t => t.count)
            .Take(10)
            .ToList();

            return Json(new {
                success = true,
                totalQuestionsCount = totalCount,
                categories = categories.Select(c => new {
                    categoryName = c.CategoryName,
                    count = c.Count,
                    percentage = totalCount > 0 ? Math.Round((double)c.Count * 100.0 / totalCount, 1) : 0,
                    topics = c.Topics.Select(t => new { topicName = t.TopicName, count = t.Count }).ToList()
                }),
                topTopics = allTopics
            });
        }

        [HttpGet]
        public async Task<IActionResult> PendingRequests()
        {
            using var conn = new SqlConnection(_connectionString);
            var requests = await conn.QueryAsync<dynamic>(@"
                SELECT R.*, B.BranchName 
                FROM RegistrationRequests R
                LEFT JOIN Branches B ON R.BranchId = B.Id
                WHERE R.Status = 'Pending'
                ORDER BY R.RequestDate DESC");

            var activeWeeklyExams = (await conn.QueryAsync<dynamic>(@"
                SELECT E.Id, E.Title, E.StartTime, E.EndTime, E.DurationInMinutes,
                       CASE WHEN E.EndTime IS NULL OR E.EndTime >= GETDATE() THEN 1 ELSE 0 END AS IsLiveWindow
                FROM Exams E WITH(NOLOCK)
                LEFT JOIN ExamTypes ET WITH(NOLOCK) ON E.ExamTypeId = ET.Id
                WHERE E.IsActive = 1
                  AND ISNULL(E.IsQuiz, 0) = 0
                  AND (E.WaveId IS NULL OR E.WaveId <= 0)
                  AND (ET.TypeName IS NULL OR LOWER(ET.TypeName) NOT LIKE '%wave%')
                  AND (E.EndTime IS NULL OR E.EndTime >= DATEADD(day, -7, GETDATE()))
                ORDER BY CASE WHEN E.EndTime IS NULL OR E.EndTime >= GETDATE() THEN 0 ELSE 1 END, E.StartTime DESC, E.Id DESC")).ToList();

            ViewBag.ActiveWeeklyExams = activeWeeklyExams;
            return View(requests);
        }

        [HttpPost]
        public async Task<IActionResult> ApproveRequest(int requestId, List<int>? weeklyExamIds = null, bool assignWeeklySelection = false)
        {
            using var conn = new SqlConnection(_connectionString);
            var req = await conn.QueryFirstOrDefaultAsync<RegistrationRequest>(
                "SELECT Id, FullName, Email, Gmail, UserCode, PasswordHash AS Password, JobTitle, Shift, PhoneNumber, BranchId, Notes, Status FROM RegistrationRequests WHERE Id = @Id", 
                new { Id = requestId });
            
            if (req == null || req.Status != "Pending") return Json(new { success = false, message = "Request not found or already processed." });

            // Check if user code already exists in AspNetUsers
            var existingUserByCode = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT Email, UserCode FROM AspNetUsers WHERE UserCode = @Code", 
                new { Code = req.UserCode });

            if (existingUserByCode != null)
            {
                return Json(new { success = false, message = "هذا الكود مسجل مسبقاً لمستخدم آخر." });
            }

            // 1. Prepare RegisterDTO
            int? shiftId = null;
            if (int.TryParse(req.Shift, out int parsedShiftId) && parsedShiftId > 0)
            {
                shiftId = parsedShiftId;
            }

            int? branchId = req.BranchId;
            if (branchId <= 0) branchId = null;
            
            string targetRole = "User";
            if (!string.IsNullOrEmpty(req.JobTitle))
            {
                var jobLower = req.JobTitle.ToLower();
                if (jobLower.Contains("صيدل") || jobLower.Contains("\u0635\u064a\u062f\u0644") || jobLower.Contains("pharmacist") || jobLower.Contains("ØµÙŠØ¯Ù„ÙŠ")) 
                    targetRole = "Pharmacist";
                else if (jobLower.Contains("مساعد") || jobLower.Contains("\u0645\u0633\u0627\u0639\u062f") || jobLower.Contains("assistant") || jobLower.Contains("Ù…Ø³Ø§Ø¹Ø¯")) 
                    targetRole = "Assistant";
                else if (jobLower.Contains("مدير") || jobLower.Contains("\u0645\u062f\u064a\u0631") || jobLower.Contains("manager") || jobLower.Contains("Ù…Ø¯ÙŠØ±")) 
                    targetRole = "Branch Manager";
            }

            var registerDto = new RegisterDTO
            {
                UserName = req.FullName,
                FullName = req.FullName,
                Email = req.Email,
                Password = req.Password,
                Phone = req.PhoneNumber,
                BranchId = branchId,
                ShiftId = shiftId,
                RoleName = targetRole,
                UserCode = req.UserCode,
                CertificateCode = null
            };

            // 2. Use AuthService to Register
            var result = await _authService.RegisterAsync(registerDto);
            
            if (result.Succeeded)
            {
                // 3. Update Request Status
                string adminName = User.Identity?.Name ?? "Admin";
                await conn.ExecuteAsync("UPDATE RegistrationRequests SET Status = 'Approved', ProcessedDate = GETDATE(), ProcessedBy = @By WHERE Id = @Id", 
                    new { Id = requestId, By = adminName });

                // 4. Ensure AspNetUsers has exact audit and creation source
                await conn.ExecuteAsync(@"
                    UPDATE AspNetUsers 
                    SET CreatedAt = ISNULL(CreatedAt, GETDATE()),
                        CreatedBy = @By,
                        CreationSource = 'Accept New Come',
                        UpdatedAt = GETDATE(),
                        UpdatedBy = @By
                    WHERE (Email = @Email) OR (UserCode IS NOT NULL AND LTRIM(RTRIM(UserCode)) <> '' AND UserCode = @Code)", 
                    new { By = adminName, Email = req.Email.Trim(), Code = req.UserCode?.Trim() });

                // 5. Auto-assign new user to any currently active Weekly Exam
                int assignedExamsCount = 0;
                var newUserId = await conn.QueryFirstOrDefaultAsync<string>(@"
                    SELECT TOP 1 Id 
                    FROM AspNetUsers WITH(NOLOCK)
                    WHERE Email = @Email 
                       OR (UserCode IS NOT NULL AND LTRIM(RTRIM(UserCode)) <> '' AND UserCode = @Code)
                    ORDER BY CASE WHEN Email = @Email THEN 0 ELSE 1 END",
                    new { Email = req.Email.Trim(), Code = req.UserCode?.Trim() });

                if (!string.IsNullOrEmpty(newUserId))
                {
                    if (assignWeeklySelection)
                    {
                        var selectedIds = (weeklyExamIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
                        if (selectedIds.Any())
                        {
                            string assignSelectedSql = @"
                                INSERT INTO ExamAssignments (ExamId, StudentId, ScheduledStartTime, ScheduledEndTime, IsEmailSent)
                                SELECT E.Id, @UserId, ISNULL(E.StartTime, GETDATE()), ISNULL(E.EndTime, DATEADD(day, 7, GETDATE())), 0
                                FROM Exams E WITH(NOLOCK)
                                WHERE E.Id IN @ExamIds
                                  AND NOT EXISTS (
                                      SELECT 1 FROM ExamAssignments EA WITH(NOLOCK)
                                      WHERE EA.ExamId = E.Id AND EA.StudentId = @UserId
                                  );";
                            assignedExamsCount = await conn.ExecuteAsync(assignSelectedSql, new { UserId = newUserId, ExamIds = selectedIds });
                        }
                    }
                    else
                    {
                        // Find all active weekly exams (IsActive = 1, (EndTime IS NULL OR EndTime >= GETDATE()), not wave-specific)
                        string assignWeeklySql = @"
                            INSERT INTO ExamAssignments (ExamId, StudentId, ScheduledStartTime, ScheduledEndTime, IsEmailSent)
                            SELECT E.Id, @UserId, ISNULL(E.StartTime, GETDATE()), ISNULL(E.EndTime, DATEADD(day, 7, GETDATE())), 0
                            FROM Exams E WITH(NOLOCK)
                            LEFT JOIN ExamTypes ET WITH(NOLOCK) ON E.ExamTypeId = ET.Id
                            WHERE E.IsActive = 1
                              AND (E.EndTime IS NULL OR E.EndTime >= GETDATE())
                              AND (E.WaveId IS NULL OR E.WaveId <= 0)
                              AND (ET.TypeName IS NULL OR LOWER(ET.TypeName) NOT LIKE '%wave%')
                              AND NOT EXISTS (
                                  SELECT 1 FROM ExamAssignments EA WITH(NOLOCK)
                                  WHERE EA.ExamId = E.Id AND EA.StudentId = @UserId
                              );";

                        assignedExamsCount = await conn.ExecuteAsync(assignWeeklySql, new { UserId = newUserId });
                    }
                }

                string? approvedBranchName = null;
                if (branchId.HasValue && branchId.Value > 0)
                {
                    approvedBranchName = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT TOP 1 BranchName FROM Branches WITH(NOLOCK) WHERE Id = @Bid",
                        new { Bid = branchId.Value });
                }

                DispatchWelcomeEmailInBackground(
                    req.Email,
                    req.FullName,
                    req.UserCode,
                    "كلمة المرور المسجلة عند تقديم الطلب",
                    approvedBranchName,
                    targetRole,
                    "Welcome_NewCome");

                string successMsg = assignedExamsCount > 0 
                    ? $"تمت الموافقة على الطلب، إرسال الإيميل الترحيبي، وتعيين المستخدم في {assignedExamsCount} امتحان أسبوعي نشط بنجاح!" 
                    : "تمت الموافقة على الطلب وإرسال الإيميل الترحيبي بنجاح!";

                return Json(new { success = true, message = successMsg, assignedExamsCount = assignedExamsCount });
            }

            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            return Json(new { success = false, message = "Error creating user: " + errors });
        }

        private string ResolvePublicLoginUrl()
        {
            try
            {
                if (Request?.Host.HasValue == true)
                {
                    var host = Request.Host.Host.ToLowerInvariant();
                    if (!host.StartsWith("localhost") && !host.StartsWith("127.") && !host.StartsWith("192.168."))
                    {
                        return $"{Request.Scheme}://{Request.Host}/Auth/Login";
                    }
                }
            }
            catch { }
            return "https://academy.eltarshouby.com/Auth/Login";
        }

        private void DispatchWelcomeEmailInBackground(
            string? toEmail,
            string? candidateName,
            string? userCode,
            string? passwordDisplay,
            string? branchName,
            string? roleName,
            string eventSource)
        {
            if (string.IsNullOrWhiteSpace(toEmail) || !toEmail.Contains("@")) return;

            string cleanEmail = toEmail.Trim();
            string loginUrl = ResolvePublicLoginUrl();
            string subject = "مرحباً بك في منصة أكاديمية الطرشوبي للتدريب والتطوير ✨";
            string htmlBody = Exam.Services.RabbitMQ.EmailTemplateHelper.BuildWelcomeEmail(
                candidateName ?? cleanEmail,
                cleanEmail,
                userCode ?? "--",
                string.IsNullOrWhiteSpace(passwordDisplay) ? "كلمة المرور المسجلة بحسابك" : passwordDisplay,
                branchName ?? "--",
                roleName ?? "Trainee",
                loginUrl);

            var msg = new Exam.Services.RabbitMQ.EmailNotificationMessage
            {
                To = cleanEmail,
                Subject = subject,
                BodyHtml = htmlBody,
                CandidateName = candidateName ?? cleanEmail,
                UserCode = userCode ?? "--",
                BranchName = branchName ?? "--",
                SessionOrWaveName = "Welcome Account Activation",
                SessionDate = DateTime.Now.ToString("yyyy-MM-dd"),
                EventType = eventSource
            };

            _ = Task.Run(async () =>
            {
                try
                {
                    if (_rabbitMqProducer != null)
                    {
                        await _rabbitMqProducer.EnqueueEmailAsync(msg);
                    }
                    else if (_emailSender != null)
                    {
                        await _emailSender.SendEmailAsync(cleanEmail, subject, htmlBody);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Welcome Email Dispatch Error ({cleanEmail}): {ex.Message}");
                }
            });
        }

        [HttpPost]
        public async Task<IActionResult> RejectRequest(int requestId)
        {
            using var conn = new SqlConnection(_connectionString);
            var req = await conn.QueryFirstOrDefaultAsync<RegistrationRequest>("SELECT Id, Status, FullName, Email FROM RegistrationRequests WHERE Id = @Id", new { Id = requestId });
            
            if (req == null || req.Status != "Pending") return Json(new { success = false, message = "Request not found." });

            // 1. Update Status to Rejected
            await conn.ExecuteAsync("UPDATE RegistrationRequests SET Status = 'Rejected', ProcessedDate = GETDATE(), ProcessedBy = @By WHERE Id = @Id", 
                new { Id = requestId, By = User.Identity.Name });

            return Json(new { success = true, message = "Request rejected successfully." });
        }

        [HttpGet]
        public async Task<IActionResult> CheckExistence(string email, string code)
        {
            using var conn = new SqlConnection(_connectionString);
            var existingUser = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT Email, UserCode FROM AspNetUsers WHERE UserCode = @Code", 
                new { Code = code });

            if (existingUser != null)
            {
                return Json(new { exists = true, message = "هذا الكود مسجل مسبقاً لمستخدم آخر." });
            }

            return Json(new { exists = false, message = "هذا الكود جديد بالكامل، لم يتم العثور على كود مكرر." });
        }

        [Authorize(Roles = "Admin")]
        [HttpPost]
        public async Task<IActionResult> ToggleExamStatus(int id, bool isActive)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.ExecuteAsync("UPDATE Exams SET IsActive = @IsActive WHERE Id = @Id", new { Id = id, IsActive = isActive });

            return Json(new { 
                success = true, 
                isActive = isActive, 
                message = isActive 
                    ? "تم تفعيل الامتحان بنجاح (بدون إعادة تعيين أو إرسال إيميلات)" 
                    : "تم إلغاء تفعيل الامتحان بنجاح" 
            });
        }

        public async Task<IActionResult> Exams(int? typeId = null)
        {
            ViewBag.SelectedTypeId = typeId;
            ViewBag.ExamTypes = (await _examService.GetAllExamTypesAsync()).Where(t => t.Id != 9 && !(t.TypeName ?? "").ToLower().Contains("quiz"));
            var exams = await _examService.GetAllExamsWithDetailsAsync();
            exams = exams.Where(e => e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz).ToList();
            return View(exams);
        }

        public async Task<IActionResult> WeeklyExams()
        {
            ViewBag.ExamTypes = (await _examService.GetAllExamTypesAsync()).Where(t => !(t.TypeName ?? "").ToLower().Contains("wave") && t.Id != 9 && !(t.TypeName ?? "").ToLower().Contains("quiz"));
            var exams = await _examService.GetAllExamsWithDetailsAsync();
            var weeklyExams = exams.Where(e => !(e.ExamType ?? "").ToLower().Contains("wave") && e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz).ToList();
            return View(weeklyExams);
        }

        public async Task<IActionResult> WaveExams()
        {
            ViewBag.ExamTypes = (await _examService.GetAllExamTypesAsync()).Where(t => (t.TypeName ?? "").ToLower().Contains("wave") && t.Id != 9 && !(t.TypeName ?? "").ToLower().Contains("quiz"));
            ViewBag.Waves = await _examService.GetAllWavesAsync();
            var exams = await _examService.GetAllExamsWithDetailsAsync();
            var waveExams = exams.Where(e => (e.ExamType ?? "").ToLower().Contains("wave") && e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz).ToList();
            return View(waveExams);
        }

        // Admin filter: waves dropdown
        [HttpGet]
        public async Task<IActionResult> GetWaves()
        {
            var waves = await _examService.GetAllWavesAsync();
            return Json(waves);
        }

        // Admin filter: exams dropdown results
        // examTypeId: 0 => all exam types
        // waveId: 0 => ignored (caller should ensure waveId is provided when needed)
        [HttpGet]
        public async Task<IActionResult> GetExamsForFilter(int examTypeId, int waveId = 0)
        {
            IEnumerable<Exam.DTOs.adminExamDto> exams;

            if (waveId > 0)
            {
                exams = await _examService.GetExamsByWaveIdAsync(waveId);
            }
            else if (examTypeId == 0)
            {
                exams = await _examService.GetAllExamsWithDetailsAsync();
            }
            else
            {
                exams = await _examService.GetExamsByTypeAsync(examTypeId);
            }

            if (examTypeId != 0 || waveId != 0)
            {
                exams = exams.Where(e =>
                {
                    bool isWaveyRecord = (e.ExamType ?? "").ToLower().Contains("wave");
                    if (isWaveyRecord)
                    {
                        return !string.IsNullOrEmpty(e.WaveName);
                    }
                    return true;
                });
            }

            exams = exams.Where(e => e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz);

            return Json(exams);
        }

        [HttpGet]
        public async Task<IActionResult> GetWeeklyExamsForFilter(int examTypeId = 0)
        {
            var exams = await _examService.GetAllExamsWithDetailsAsync();
            var weeklyExams = exams.Where(e => !(e.ExamType ?? "").ToLower().Contains("wave") && e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz);
            
            if (examTypeId > 0) {
                var allTypes = await _examService.GetAllExamTypesAsync();
                var targetTypeName = allTypes.FirstOrDefault(t => t.Id == examTypeId)?.TypeName;
                weeklyExams = weeklyExams.Where(e => e.ExamType == targetTypeName);
            }
            
            return Json(weeklyExams);
        }

        [HttpGet]
        public async Task<IActionResult> GetWaveExamsForFilter(int waveId = 0, int examTypeId = 0)
        {
            IEnumerable<Exam.DTOs.adminExamDto> exams;

            if (waveId > 0)
            {
                exams = await _examService.GetExamsByWaveIdAsync(waveId);
            }
            else
            {
                exams = await _examService.GetAllExamsWithDetailsAsync();
            }

            var waveExams = exams.Where(e => (e.ExamType ?? "").ToLower().Contains("wave") && e.ExamTypeId != 9 && !(e.ExamType ?? "").Equals("Quiz", StringComparison.OrdinalIgnoreCase) && !e.IsQuiz);

            if (examTypeId > 0) {
                var allTypes = await _examService.GetAllExamTypesAsync();
                var targetTypeName = allTypes.FirstOrDefault(t => t.Id == examTypeId)?.TypeName;
                waveExams = waveExams.Where(e => e.ExamType == targetTypeName);
            }

            return Json(waveExams);
        }

        [HttpGet]
        public async Task<IActionResult> GetStudents()
        {
            var students = await _examService.GetAllStudentsAsync();
            return Json(students);
        }

        [HttpGet]
        public async Task<IActionResult> GetGenerationRules(int examId)
        {
            using var conn = new SqlConnection(_connectionString);
            var rules = await conn.QueryAsync<ExamGenerationRuleDto>(
                @"SELECT r.*, c.CategoryName, t.TopicName
                  FROM ExamGenerationRules r 
                  LEFT JOIN Categories c ON r.CategoryId = c.Id 
                  LEFT JOIN Topics t ON r.TopicId = t.Id
                  WHERE r.ExamId = @ExamId
                  ORDER BY r.Id ASC",
                new { ExamId = examId }
            );
            return Json(rules);
        }

        public class AuditRuleInputDto
        {
            public int CategoryId { get; set; }
            public int? TopicId { get; set; }
            public string? TargetRole { get; set; }
            public int EasyCount { get; set; }
            public int MediumCount { get; set; }
            public int HardCount { get; set; }
        }

        [AcceptVerbs("GET", "POST")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> AuditExamInjectionRules(int examId)
        {
            try
            {
                List<AuditRuleInputDto>? liveRules = null;
                if (HttpMethods.IsPost(Request.Method) && Request.ContentLength > 0)
                {
                    liveRules = await System.Text.Json.JsonSerializer.DeserializeAsync<List<AuditRuleInputDto>>(
                        Request.Body,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }

                using var conn = new SqlConnection(_connectionString);
                List<dynamic> rules;

                if (liveRules != null && liveRules.Any())
                {
                    var catNames = (await conn.QueryAsync<(int Id, string CategoryName)>("SELECT Id, CategoryName FROM Categories WITH (NOLOCK)"))
                        .ToDictionary(x => x.Id, x => x.CategoryName);
                    var topicNames = (await conn.QueryAsync<(int Id, string TopicName)>("SELECT Id, TopicName FROM Topics WITH (NOLOCK)"))
                        .ToDictionary(x => x.Id, x => x.TopicName);

                    rules = liveRules.Select((lr, idx) => (dynamic)new
                    {
                        Id = idx + 1,
                        ExamId = examId,
                        TargetRole = string.IsNullOrWhiteSpace(lr.TargetRole) ? "All" : lr.TargetRole,
                        CategoryId = lr.CategoryId,
                        CategoryName = catNames.TryGetValue(lr.CategoryId, out var cn) ? cn : "Unknown Category",
                        TopicId = (lr.TopicId.HasValue && lr.TopicId.Value > 0) ? lr.TopicId : null,
                        TopicName = (lr.TopicId.HasValue && lr.TopicId.Value > 0 && topicNames.TryGetValue(lr.TopicId.Value, out var tn)) ? tn : "All Topics",
                        EasyCount = Math.Max(0, lr.EasyCount),
                        MediumCount = Math.Max(0, lr.MediumCount),
                        HardCount = Math.Max(0, lr.HardCount)
                    }).ToList();
                }
                else
                {
                    rules = (await conn.QueryAsync<dynamic>(@"
                        SELECT r.Id, r.ExamId, r.TargetRole, r.CategoryId, c.CategoryName, 
                               r.TopicId, t.TopicName, r.EasyCount, r.MediumCount, r.HardCount
                        FROM ExamGenerationRules r
                        LEFT JOIN Categories c ON r.CategoryId = c.Id
                        LEFT JOIN Topics t ON r.TopicId = t.Id
                        WHERE r.ExamId = @ExamId
                        ORDER BY r.TargetRole, c.CategoryName, t.TopicName",
                        new { ExamId = examId })).ToList();
                }

                if (!rules.Any())
                {
                    return Json(new {
                        success = true,
                        hasRules = false,
                        message = "No dynamic injection rules are configured for this exam."
                    });
                }

                var examInfo = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT Id, Title, TotalQuestionsToShow, ExamTypeId FROM Exams WHERE Id = @ExamId", new { ExamId = examId });
                var examTypeName = examInfo?.ExamTypeId != null
                    ? await conn.QueryFirstOrDefaultAsync<string>("SELECT TypeName FROM ExamTypes WHERE Id = @Id", new { Id = (int)examInfo.ExamTypeId })
                    : "";
                int ptsPerQuestion = (!string.IsNullOrEmpty(examTypeName) && examTypeName.Contains("wave", StringComparison.OrdinalIgnoreCase)) ? 2 : 1;

                var ruleAudits = new List<object>();
                int totalShortages = 0;

                var roleStats = new Dictionary<string, (int required, int available, int deficit)>(StringComparer.OrdinalIgnoreCase);

                foreach (var r in rules)
                {
                    int catId = (int)r.CategoryId;
                    int? topicId = r.TopicId != null ? (int?)r.TopicId : null;
                    string targetRole = string.IsNullOrWhiteSpace((string)r.TargetRole) ? "All" : (string)r.TargetRole;
                    string catName = (string)r.CategoryName ?? "Unknown Category";
                    string topicName = (string)r.TopicName ?? "All Topics";
                    int easyReq = (int)r.EasyCount;
                    int medReq = (int)r.MediumCount;
                    int hardReq = (int)r.HardCount;
                    int totalReq = easyReq + medReq + hardReq;

                    var counts = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT 
                            ISNULL(SUM(CASE WHEN Difficulty = 1 OR Difficulty = 0 THEN 1 ELSE 0 END), 0) AS EasyAvail,
                            ISNULL(SUM(CASE WHEN Difficulty = 2 THEN 1 ELSE 0 END), 0) AS MedAvail,
                            ISNULL(SUM(CASE WHEN Difficulty = 3 THEN 1 ELSE 0 END), 0) AS HardAvail,
                            COUNT(1) AS TotalAvail
                        FROM Questions WITH (NOLOCK)
                        WHERE CategoryId = @CatId
                          AND (@TopicId IS NULL OR TopicId = @TopicId)",
                        new { CatId = catId, TopicId = topicId });

                    int easyAvail = counts != null ? (int)counts.EasyAvail : 0;
                    int medAvail = counts != null ? (int)counts.MedAvail : 0;
                    int hardAvail = counts != null ? (int)counts.HardAvail : 0;
                    int totalAvail = counts != null ? (int)counts.TotalAvail : 0;

                    int easyDeficit = Math.Max(0, easyReq - easyAvail);
                    int medDeficit = Math.Max(0, medReq - medAvail);
                    int hardDeficit = Math.Max(0, hardReq - hardAvail);
                    int ruleDeficit = easyDeficit + medDeficit + hardDeficit;

                    totalShortages += ruleDeficit;

                    if (!roleStats.ContainsKey(targetRole))
                        roleStats[targetRole] = (0, 0, 0);

                    var current = roleStats[targetRole];
                    roleStats[targetRole] = (
                        current.required + totalReq,
                        current.available + Math.Min(totalReq, totalAvail),
                        current.deficit + ruleDeficit
                    );

                    ruleAudits.Add(new {
                        ruleId = (int)r.Id,
                        targetRole,
                        categoryId = catId,
                        categoryName = catName,
                        topicId = topicId,
                        topicName = topicName,
                        easyReq,
                        medReq,
                        hardReq,
                        easyAvail,
                        medAvail,
                        hardAvail,
                        easyDeficit,
                        medDeficit,
                        hardDeficit,
                        required = new { easy = easyReq, medium = medReq, hard = hardReq, total = totalReq },
                        available = new { easy = easyAvail, medium = medAvail, hard = hardAvail, total = totalAvail },
                        deficits = new { easy = easyDeficit, medium = medDeficit, hard = hardDeficit, total = ruleDeficit },
                        isHealthy = ruleDeficit == 0
                    });
                }

                var roleSummary = roleStats.Select(kv => new {
                    role = kv.Key,
                    requiredQuestions = kv.Value.required,
                    totalRequired = kv.Value.required,
                    totalPoints = kv.Value.required * ptsPerQuestion,
                    availableQuestions = kv.Value.available,
                    totalAvailable = kv.Value.available,
                    deficit = kv.Value.deficit,
                    isHealthy = kv.Value.deficit == 0
                }).ToList();

                bool healthy = totalShortages == 0;

                return Json(new {
                    success = true,
                    hasRules = true,
                    examTitle = examInfo?.Title ?? "Exam #" + examId,
                    totalQuestionsToShow = examInfo?.TotalQuestionsToShow ?? 0,
                    totalRules = rules.Count,
                    totalShortages = totalShortages,
                    isHealthy = healthy,
                    isFullyHealthy = healthy,
                    roleSummary = roleSummary,
                    roleSummaries = roleSummary,
                    rules = ruleAudits
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Audit error: " + ex.Message });
            }
        }
        [HttpGet]
        public async Task<IActionResult> ExportAllStudentsToExcel()
        {
            try
            {
                var results = await _examService.GetExamResultsAsync();
                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("All Exam Results");
                    var currentRow = 1;

                    string[] headers = { "Exam Name", "Student Name", "Email", "Wave", "Branch", "Status", "Score %", "Time (Min)", "Passed" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.LightGray;
                    }

                    foreach (var item in results)
                    {
                        currentRow++;
                        worksheet.Cell(currentRow, 1).Value = item.ExamName;
                        worksheet.Cell(currentRow, 2).Value = item.StudentName;
                        worksheet.Cell(currentRow, 3).Value = item.StudentEmail;
                        worksheet.Cell(currentRow, 4).Value = item.WaveName;
                        worksheet.Cell(currentRow, 5).Value = item.BranchName;
                        worksheet.Cell(currentRow, 6).Value = item.Status;
                        worksheet.Cell(currentRow, 7).Value = item.Score;
                        worksheet.Cell(currentRow, 8).Value = item.DurationInMinutes;
                        worksheet.Cell(currentRow, 9).Value = item.IsPassed == true ? "Yes" : (item.IsPassed == false ? "No" : "N/A");
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"All_Exams_Report_{DateTime.Now:yyyyMMdd}.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return Content($"Error: {ex.Message}");
            }
        }

        private static IEnumerable<Exam.DTOs.ExamResultRowDto> FilterExamResultsByStatus(
            IEnumerable<Exam.DTOs.ExamResultRowDto> results, string? statusFilter)
        {
            if (string.IsNullOrWhiteSpace(statusFilter) || statusFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
                return results;

            var sf = statusFilter.Trim().ToLowerInvariant();
            return sf switch
            {
                "completed" => results.Where(r => !r.IsCheating && string.Equals(r.Status, "Completed", StringComparison.OrdinalIgnoreCase)),
                "failed" => results.Where(r => !r.IsCheating && (
                    (r.Status ?? "").StartsWith("Fail_", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(r.Status, "Completed", StringComparison.OrdinalIgnoreCase) && r.IsPassed == false))),
                "failed_proctor" => results.Where(r => !r.IsCheating &&
                    (r.Status ?? "").StartsWith("Fail_", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(r.Status, "Fail_Timeout", StringComparison.OrdinalIgnoreCase)),
                "fail_timeout" => results.Where(r => !r.IsCheating && string.Equals(r.Status, "Fail_Timeout", StringComparison.OrdinalIgnoreCase)),
                "cheating" => results.Where(r => r.IsCheating || string.Equals(r.Status, "Cheating", StringComparison.OrdinalIgnoreCase)),
                "inprogress" => results.Where(r => !r.IsCheating && string.Equals(r.Status, "InProgress", StringComparison.OrdinalIgnoreCase)),
                "notstarted" => results.Where(r => !r.IsCheating && string.Equals(r.Status, "Not Started", StringComparison.OrdinalIgnoreCase)),
                _ => results.Where(r => string.Equals(r.Status, statusFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            };
        }

        private static string FormatExamAttemptStatusLabel(string? status, bool isCheating = false)
        {
            if (isCheating || string.Equals(status, "Cheating", StringComparison.OrdinalIgnoreCase))
                return "محاولة غش (Cheating)";
            if (string.IsNullOrWhiteSpace(status))
                return "--";
            var s = status.Trim();
            return s.ToLowerInvariant() switch
            {
                "fail_windowblur" => "Failed (Window Blur)",
                "fail_exitfullscreen" => "Failed (Exit Fullscreen)",
                "fail_tabswitch" => "Failed (Tab Switch)",
                "fail_tabclose" => "Failed (Tab Close)",
                "fail_abandoned" => "Failed (Abandoned)",
                "fail_timeout" => "Timeout",
                _ => s
            };
        }

        [HttpGet]
        public async Task<IActionResult> ExportStudentsToExcel(int examId, string branchName = null, string search = null, string status = null)
        {
            try
            {
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    using var conn = new SqlConnection(_connectionString);
                    var examEndTime = await conn.QueryFirstOrDefaultAsync<DateTime?>(
                        "SELECT EndTime FROM Exams WHERE Id = @Id", 
                        new { Id = examId });

                    if (examEndTime.HasValue && DateTime.Now < examEndTime.Value)
                    {
                        return Content("Results are coming soon after the exam concludes.");
                    }
                }

                var results = await _examService.GetExamResultsByExamIdAsync(examId);
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    using var conn = new SqlConnection(_connectionString);
                    var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                    if (allowedBranches != null && allowedBranches.Any())
                    {
                        results = results.Where(r => allowedBranches.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                    }
                    else
                    {
                        results = Enumerable.Empty<Exam.DTOs.ExamResultRowDto>();
                    }
                }

                if (!string.IsNullOrWhiteSpace(branchName))
                {
                    var branchList = branchName.Split(',', StringSplitOptions.RemoveEmptyEntries)
                        .Select(b => b.Trim())
                        .Where(b => !b.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (branchList.Any())
                    {
                        results = results.Where(r => branchList.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                    }
                }

                results = FilterExamResultsByStatus(results, status);

                if (!string.IsNullOrEmpty(search))
                {
                    var searchLower = search.ToLower();
                    results = results.Where(r => 
                        (r.StudentName ?? "").ToLower().Contains(searchLower) ||
                        (r.StudentEmail ?? "").ToLower().Contains(searchLower) ||
                        (r.UserCode ?? "").ToLower().Contains(searchLower) ||
                        (r.BranchName ?? "").ToLower().Contains(searchLower) ||
                        (r.Status ?? "").ToLower().Contains(searchLower)
                    );
                }

                var examInfo = await _examService.GetExamByIdAsync(examId);
                string examTitle = examInfo?.Title ?? "Exam";

                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Exam Participation Report");
                    var currentRow = 1;

                    // Header Info
                    worksheet.Cell(currentRow, 1).Value = "Exam:";
                    worksheet.Cell(currentRow, 2).Value = examTitle;
                    currentRow++;
                    worksheet.Cell(currentRow, 1).Value = "Generated:";
                    worksheet.Cell(currentRow, 2).Value = DateTime.Now.ToString("g");
                    currentRow += 2;

                    string[] headers = { "Student Name", "Email", "Batch/Wave", "Branch", "Status", "Start Time", "End Time", "Score (%)", "Points", "Available", "Time (Min)", "Passed", "User Code" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F46E5");
                        cell.Style.Font.FontColor = XLColor.White;
                    }

                    foreach (var item in results)
                    {
                        currentRow++;
                        bool isCheat = item.IsCheating || string.Equals(item.Status, "Cheating", StringComparison.OrdinalIgnoreCase);
                        worksheet.Cell(currentRow, 1).Value = item.StudentName;
                        worksheet.Cell(currentRow, 2).Value = item.StudentEmail;
                        worksheet.Cell(currentRow, 3).Value = item.WaveName ?? "Global";
                        worksheet.Cell(currentRow, 4).Value = item.BranchName ?? "Global";
                        worksheet.Cell(currentRow, 5).Value = FormatExamAttemptStatusLabel(item.Status, isCheat);
                        worksheet.Cell(currentRow, 6).Value = item.ActualStartTime.HasValue ? item.ActualStartTime.Value.ToString("hh:mm tt") : "--";
                        worksheet.Cell(currentRow, 7).Value = item.ActualEndTime.HasValue ? item.ActualEndTime.Value.ToString("hh:mm tt") : "--";
                        worksheet.Cell(currentRow, 8).Value = isCheat ? 0m : item.Score;
                        worksheet.Cell(currentRow, 9).Value = isCheat ? 0m : item.FinalScore;
                        worksheet.Cell(currentRow, 10).Value = item.TotalScoreAvailable;
                        worksheet.Cell(currentRow, 11).Value = item.DurationInMinutes;
                        worksheet.Cell(currentRow, 12).Value = isCheat ? "No (محاولة غش)" : (item.IsPassed == true ? "Yes" : (item.IsPassed == false ? "No" : "N/A"));
                        worksheet.Cell(currentRow, 13).Value = item.UserCode;
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{examTitle.Replace(" ", "_")}_Report.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return Content($"Error: {ex.Message}");
            }
        }

        [HttpGet]
        public async Task<IActionResult> ExportWaveResultsToExcel(int? waveId = null, string? waveIds = null, int? month = null, int? year = null, int? branchId = null, string? branches = null, string? status = null)
        {
            try
            {
                var allWaves = (await _examService.GetAllWavesAsync()).ToList();
                var targetWaves = allWaves;

                if (year.HasValue && year.Value > 0)
                    targetWaves = targetWaves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Year == year.Value).ToList();
                if (month.HasValue && month.Value > 0)
                    targetWaves = targetWaves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Month == month.Value).ToList();

                List<int> selectedWaveIds = new List<int>();
                string waveName = "All_Waves";

                if (!string.IsNullOrWhiteSpace(waveIds))
                {
                    var idTokens = waveIds.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var token in idTokens)
                    {
                        if (int.TryParse(token.Trim(), out int wid))
                        {
                            if (wid > 0) selectedWaveIds.Add(wid);
                        }
                    }
                }

                if (!selectedWaveIds.Any() && waveId.HasValue && waveId.Value > 0)
                {
                    selectedWaveIds.Add(waveId.Value);
                }

                List<Exam.DTOs.WaveStudentResultDto> results;

                if (selectedWaveIds.Any())
                {
                    if (selectedWaveIds.Count == 1)
                    {
                        var waveInfo = allWaves.FirstOrDefault(w => w.Id == selectedWaveIds[0]);
                        waveName = waveInfo?.WaveName ?? $"Wave_{selectedWaveIds[0]}";
                    }
                    else
                    {
                        waveName = $"{selectedWaveIds.Count}_Waves";
                    }
                    results = (await _examService.GetWaveAggregateResultsBatchAsync(selectedWaveIds)).ToList();
                }
                else
                {
                    // No specific wave selected or -1/0 -> fetch all target waves
                    var targetIds = targetWaves.Select(w => w.Id).ToList();
                    results = (await _examService.GetWaveAggregateResultsBatchAsync(targetIds)).ToList();
                }

                // Branch manager restriction
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    if (currentUser != null && currentUser.BranchId.HasValue)
                    {
                        using var conn = new SqlConnection(_connectionString);
                        var branchName = await conn.QueryFirstOrDefaultAsync<string>(
                            "SELECT BranchName FROM Branches WHERE Id = @Id",
                            new { Id = currentUser.BranchId.Value });
                        if (!string.IsNullOrEmpty(branchName))
                        {
                            results = results.Where(r => string.Equals(r.BranchName, branchName, StringComparison.OrdinalIgnoreCase)).ToList();
                        }
                        else
                        {
                            results = new List<Exam.DTOs.WaveStudentResultDto>();
                        }
                    }
                    else
                    {
                        results = new List<Exam.DTOs.WaveStudentResultDto>();
                    }
                }

                // User branch filter by Id
                if (branchId.HasValue && branchId.Value > 0)
                {
                    var allBranches = await _examService.GetAllBranchesAsync();
                    var selectedBranch = allBranches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                    if (selectedBranch != null)
                    {
                        results = results.Where(r => string.Equals(r.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }

                // User multi-branch filter by names
                if (!string.IsNullOrWhiteSpace(branches) && !branches.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var branchTokens = branches.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(b => b.Trim().ToLowerInvariant())
                        .ToHashSet();

                    if (branchTokens.Any())
                    {
                        results = results.Where(r => branchTokens.Contains((r.BranchName ?? "").Trim().ToLowerInvariant())).ToList();
                    }
                }

                if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var st = status.Trim().ToLowerInvariant();
                    results = st switch
                    {
                        "certified" => results.Where(r => !r.IsCheating && string.Equals(r.WaveStatus, "CERTIFIED", StringComparison.OrdinalIgnoreCase)).ToList(),
                        "pass" => results.Where(r => !r.IsCheating && string.Equals(r.WaveStatus, "PASS", StringComparison.OrdinalIgnoreCase)).ToList(),
                        "completed" => results.Where(r => !r.IsCheating && !string.Equals(r.WaveStatus, "INCOMPLETE", StringComparison.OrdinalIgnoreCase)).ToList(),
                        "failed" => results.Where(r => !r.IsCheating && (
                            string.Equals(r.WaveStatus, "FAILED", StringComparison.OrdinalIgnoreCase) ||
                            (r.Status ?? "").StartsWith("Fail_", StringComparison.OrdinalIgnoreCase))).ToList(),
                        "failed_proctor" => results.Where(r => !r.IsCheating &&
                            (r.Status ?? "").StartsWith("Fail_", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(r.Status, "Fail_Timeout", StringComparison.OrdinalIgnoreCase)).ToList(),
                        "cheating" => results.Where(r => r.IsCheating || string.Equals(r.WaveStatus, "CHEATING", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Status, "Cheating", StringComparison.OrdinalIgnoreCase)).ToList(),
                        "incomplete" or "notstarted" => results.Where(r => !r.IsCheating && string.Equals(r.WaveStatus, "INCOMPLETE", StringComparison.OrdinalIgnoreCase)).ToList(),
                        _ => results
                    };
                }

                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Wave Performance Report");
                    var currentRow = 1;

                    // Header Info
                    worksheet.Cell(currentRow, 1).Value = "Wave:";
                    worksheet.Cell(currentRow, 2).Value = waveName;
                    currentRow++;
                    worksheet.Cell(currentRow, 1).Value = "Generated:";
                    worksheet.Cell(currentRow, 2).Value = DateTime.Now.ToString("g");
                    currentRow += 2;

                    string[] headers = { "Student Name", "Email", "User Code", "Role", "Batch/Wave", "Branch", "Attempt Status", "Start Time", "Finish Time", "Time (M)", "Exams Completed", "Exams Assigned", "Total Score", "Total Available", "Aggregate (%)", "Wave Status" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F46E5");
                        cell.Style.Font.FontColor = XLColor.White;
                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    }
                    currentRow++;

                    foreach (var r in results)
                    {
                        bool isCheat = r.IsCheating || string.Equals(r.WaveStatus, "CHEATING", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Status, "Cheating", StringComparison.OrdinalIgnoreCase);
                        bool isExternalCertNoScore = !isCheat && r.TotalAvailable <= 0 && string.Equals(r.WaveStatus, "CERTIFIED", StringComparison.OrdinalIgnoreCase);

                        worksheet.Cell(currentRow, 1).Value = r.StudentName;
                        worksheet.Cell(currentRow, 2).Value = r.StudentEmail;
                        worksheet.Cell(currentRow, 3).Value = r.UserCode;
                        worksheet.Cell(currentRow, 4).Value = r.RoleName;
                        worksheet.Cell(currentRow, 5).Value = r.WaveName;
                        worksheet.Cell(currentRow, 6).Value = r.BranchName;
                        worksheet.Cell(currentRow, 7).Value = FormatExamAttemptStatusLabel(r.Status, isCheat);
                        worksheet.Cell(currentRow, 8).Value = r.ActualStartTime.HasValue ? r.ActualStartTime.Value.ToString("yyyy-MM-dd HH:mm") : "--";
                        worksheet.Cell(currentRow, 9).Value = r.ActualEndTime.HasValue ? r.ActualEndTime.Value.ToString("yyyy-MM-dd HH:mm") : "--";
                        worksheet.Cell(currentRow, 10).Value = r.DurationInMinutes > 0 ? r.DurationInMinutes : "--";
                        worksheet.Cell(currentRow, 11).Value = r.ExamsCompleted;
                        worksheet.Cell(currentRow, 12).Value = r.ExamsAssigned;
                        if (isExternalCertNoScore)
                        {
                            worksheet.Cell(currentRow, 13).Value = "--";
                            worksheet.Cell(currentRow, 14).Value = "--";
                            worksheet.Cell(currentRow, 15).Value = "--";
                        }
                        else
                        {
                            worksheet.Cell(currentRow, 13).Value = isCheat ? 0m : r.TotalScore;
                            worksheet.Cell(currentRow, 14).Value = r.TotalAvailable;
                            worksheet.Cell(currentRow, 15).Value = isCheat ? 0 : Math.Round(r.AggregatePercentage, 1);
                        }
                        worksheet.Cell(currentRow, 16).Value = isCheat ? "محاولة غش (CHEATING)" : r.WaveStatus;
                        currentRow++;
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Wave_Performance_Report_{waveName.Replace(" ", "_")}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return BadRequest("Error generating report: " + ex.Message);
            }
        }

        [HttpGet]
        public async Task<IActionResult> ExportUnassignedUsersToExcel(int? branchId = null, int? waveId = null, bool traineesOnly = true)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                string waveName = "All Waves";
                if (waveId.HasValue && waveId.Value > 0)
                {
                    var wName = await conn.ExecuteScalarAsync<string>("SELECT WaveName FROM dbo.TrainingWaves WHERE Id = @WaveId", new { WaveId = waveId.Value });
                    if (!string.IsNullOrEmpty(wName)) waveName = wName;
                }

                string sql = @"
SELECT 
    U.Id,
    ISNULL(NULLIF(U.FullName, ''), U.UserName) AS UserName,
    U.Email,
    U.UserCode,
    U.CertificateCode,
    B.BranchName,
    B.Id AS BranchId,
    R.Name AS RoleName,
    S.ShiftName,
    U.IsActive
FROM dbo.AspNetUsers U WITH(NOLOCK)
LEFT JOIN dbo.Branches B WITH(NOLOCK) ON U.BranchId = B.Id
LEFT JOIN dbo.AspNetUserRoles UR ON U.Id = UR.UserId
LEFT JOIN dbo.AspNetRoles R WITH(NOLOCK) ON UR.RoleId = R.Id
LEFT JOIN dbo.Shifts S WITH(NOLOCK) ON S.Id = U.ShiftId";

                if (waveId.HasValue && waveId.Value > 0)
                {
                    sql += " LEFT JOIN dbo.UserWaves UW WITH(NOLOCK) ON U.Id = UW.UserId AND UW.WaveId = @WaveId";
                }
                else
                {
                    sql += " LEFT JOIN dbo.UserWaves UW WITH(NOLOCK) ON U.Id = UW.UserId";
                }

                sql += @" WHERE UW.UserId IS NULL
                  AND R.Name IN ('Pharmacist', 'Assistant')";

                var users = (await conn.QueryAsync<dynamic>(sql, new { WaveId = waveId })).ToList();

                // Branch Manager / Supervisor restrictions
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                    if (allowedBranches != null && allowedBranches.Any())
                        users = users.Where(u => allowedBranches.Any(b => string.Equals((string)u.BranchName, b, StringComparison.OrdinalIgnoreCase))).ToList();
                    else
                        users = new List<dynamic>();
                }

                // Filter by specific branchId if requested
                if (branchId.HasValue && branchId.Value > 0)
                {
                    var branches = await _examService.GetAllBranchesAsync();
                    var selectedBranch = branches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                    if (selectedBranch != null)
                    {
                        users = users.Where(u => string.Equals((string)u.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }

                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Unassigned Trainees");
                    var currentRow = 1;

                    worksheet.Cell(currentRow, 1).Value = "Target Wave Context:";
                    worksheet.Cell(currentRow, 2).Value = waveId.HasValue && waveId.Value > 0 ? $"Trainees NOT in Wave ({waveName})" : "Trainees NOT in ANY Wave";
                    currentRow++;
                    worksheet.Cell(currentRow, 1).Value = "Total Unassigned:";
                    worksheet.Cell(currentRow, 2).Value = users.Count;
                    currentRow++;
                    worksheet.Cell(currentRow, 1).Value = "Generated At:";
                    worksheet.Cell(currentRow, 2).Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    currentRow += 2;

                    string[] headers = { "#", "User Name", "Email", "User Code", "Certificate Code", "Classification (Role)", "Branch", "Shift Window", "Account Status" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E11D48");
                        cell.Style.Font.FontColor = XLColor.White;
                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    }
                    currentRow++;

                    int idx = 1;
                    foreach (var u in users)
                    {
                        worksheet.Cell(currentRow, 1).Value = idx++;
                        worksheet.Cell(currentRow, 2).Value = (string)u.UserName ?? "";
                        worksheet.Cell(currentRow, 3).Value = (string)u.Email ?? "";
                        worksheet.Cell(currentRow, 4).Value = (string)u.UserCode ?? "";
                        worksheet.Cell(currentRow, 5).Value = (string)u.CertificateCode ?? "";
                        worksheet.Cell(currentRow, 6).Value = (string)u.RoleName ?? "";
                        worksheet.Cell(currentRow, 7).Value = (string)u.BranchName ?? "";
                        worksheet.Cell(currentRow, 8).Value = (string)u.ShiftName ?? "";
                        worksheet.Cell(currentRow, 9).Value = (u.IsActive == true || u.IsActive == 1) ? "Active" : "Inactive";
                        currentRow++;
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        string fileName = $"Unassigned_Trainees_{(waveId > 0 ? "Wave_" + waveId : "All_Waves")}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                    }
                }
            }
            catch (Exception ex)
            {
                return BadRequest("Error generating report: " + ex.Message);
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetUnassignedUsersList(int? branchId = null, int? waveId = null, bool traineesOnly = true)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                string waveName = "All Waves";
                if (waveId.HasValue && waveId.Value > 0)
                {
                    var wName = await conn.ExecuteScalarAsync<string>("SELECT WaveName FROM dbo.TrainingWaves WHERE Id = @WaveId", new { WaveId = waveId.Value });
                    if (!string.IsNullOrEmpty(wName)) waveName = wName;
                }

                string sql = @"
SELECT 
    U.Id,
    ISNULL(NULLIF(U.FullName, ''), U.UserName) AS UserName,
    U.Email,
    U.UserCode,
    U.CertificateCode,
    B.BranchName,
    B.Id AS BranchId,
    R.Name AS RoleName,
    S.ShiftName,
    U.IsActive
FROM dbo.AspNetUsers U WITH(NOLOCK)
LEFT JOIN dbo.Branches B WITH(NOLOCK) ON U.BranchId = B.Id
LEFT JOIN dbo.AspNetUserRoles UR ON U.Id = UR.UserId
LEFT JOIN dbo.AspNetRoles R WITH(NOLOCK) ON UR.RoleId = R.Id
LEFT JOIN dbo.Shifts S WITH(NOLOCK) ON S.Id = U.ShiftId";

                if (waveId.HasValue && waveId.Value > 0)
                {
                    sql += " LEFT JOIN dbo.UserWaves UW WITH(NOLOCK) ON U.Id = UW.UserId AND UW.WaveId = @WaveId";
                }
                else
                {
                    sql += " LEFT JOIN dbo.UserWaves UW WITH(NOLOCK) ON U.Id = UW.UserId";
                }

                sql += @" WHERE UW.UserId IS NULL
                  AND R.Name IN ('Pharmacist', 'Assistant')";

                var users = (await conn.QueryAsync<dynamic>(sql, new { WaveId = waveId })).ToList();

                // Branch Manager / Supervisor restrictions
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                    if (allowedBranches != null && allowedBranches.Any())
                        users = users.Where(u => allowedBranches.Any(b => string.Equals((string)u.BranchName, b, StringComparison.OrdinalIgnoreCase))).ToList();
                    else
                        users = new List<dynamic>();
                }

                // Filter by specific branchId if requested
                if (branchId.HasValue && branchId.Value > 0)
                {
                    var branches = await _examService.GetAllBranchesAsync();
                    var selectedBranch = branches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                    if (selectedBranch != null)
                    {
                        users = users.Where(u => string.Equals((string)u.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }

                return Json(new { success = true, waveName = waveName, count = users.Count, users = users });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Students(int? examId, int? typeId = null, int? month = null, int? year = null, string forceMode = null)
        {
            var examTypes = await _examService.GetAllExamTypesAsync();

            if (forceMode == "weekly")
            {
                examTypes = examTypes.Where(t => !(t.TypeName ?? "").ToLower().Contains("wave")).ToList();
            }

            ViewBag.ExamTypes = examTypes;
            ViewBag.SelectedTypeId = typeId;
            ViewBag.SelectedMonth = month;
            ViewBag.SelectedYear = year;

            var currentUser = await _userManager.GetUserAsync(User);
            using (var conn = new SqlConnection(_connectionString))
            {
                var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                if (allowedBranches == null)
                {
                    allowedBranches = (await conn.QueryAsync<string>("SELECT BranchName FROM Branches WHERE IsActive = 1 AND BranchName IS NOT NULL AND BranchName != '' ORDER BY BranchName")).ToList();
                }
                ViewBag.UserBranches = allowedBranches ?? new List<string>();
            }

            var exams = await _examService.GetActiveExamsForDropdownAsync(typeId, month, year);

            if (forceMode == "wavey")
            {
                exams = exams.Where(e => (e.TypeName ?? "").ToLower().Contains("wave") || (e.Title ?? "").ToLower().Contains("wave")).ToList();
            }
            else if (forceMode == "weekly")
            {
                // Always exclude wave exams from weekly dropdown regardless of role
                if (!typeId.HasValue || typeId.Value == 0)
                {
                    exams = exams.Where(e => !((e.TypeName ?? "").ToLower().Contains("wave") || (e.Title ?? "").ToLower().Contains("wave"))).ToList();
                }
            }

            ViewBag.Exams = exams;

            int selectedId = 0;
            if (examId.HasValue && exams.Any(e => e.Id == examId.Value))
            {
                selectedId = examId.Value;
            }
            else
            {
                selectedId = exams.OrderByDescending(e => e.StartTime).FirstOrDefault()?.Id ?? 0;
            }

            ViewBag.SelectedExamId = selectedId;

            if (selectedId > 0)
            {
                var exam = await _examService.GetExamByIdAsync(selectedId);
                if (exam != null)
                {
                    bool isWavey = (exam.ExamType ?? "").ToLower().Contains("wave") || 
                                   (exam.Title ?? "").ToLower().Contains("wave");
                    
                    ViewBag.ExamTitle = exam.Title;

                    if (isWavey)
                    {
                        var results = await _examService.GetExamResultsByExamIdAsync(selectedId);
                        if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                        {
                            using var conn = new SqlConnection(_connectionString);
                            var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                            if (allowedBranches != null && allowedBranches.Any())
                            {
                                results = results.Where(r => allowedBranches.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                            }
                            else
                            {
                                results = Enumerable.Empty<Exam.DTOs.ExamResultRowDto>();
                            }
                        }
                        if (forceMode == "weekly")
                        {
                            return View("WeeklyResults", Enumerable.Empty<Exam.DTOs.ExamResultRowDto>());
                        }
                        return View("Students", results);
                    }
                    else
                    {
                        return View("WeeklyResults", Enumerable.Empty<Exam.DTOs.ExamResultRowDto>());
                    }
                }
            }

            return View("WeeklyResults", Enumerable.Empty<Exam.DTOs.ExamResultRowDto>());
        }

        [HttpGet]
        public async Task<IActionResult> WaveyResults(int? waveId, int? month = null, int? year = null, int? branchId = null)
        {
            var waves = (await _examService.GetAllWavesAsync()).ToList();

            // Apply year/month filters on Wave StartDate if provided
            if (year.HasValue && year.Value > 0)
                waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Year == year.Value).ToList();
            if (month.HasValue && month.Value > 0)
                waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Month == month.Value).ToList();

            ViewBag.Waves = waves;
            ViewBag.SelectedMonth = month;
            ViewBag.SelectedYear = year;

            var branches = (await _examService.GetAllBranchesAsync()).OrderBy(b => b.BranchName).ToList();
            ViewBag.Branches = branches;
            ViewBag.SelectedBranchId = branchId;

            int selectedWaveId = waveId ?? -1;
            ViewBag.SelectedWaveId = selectedWaveId;

            List<Exam.DTOs.WaveStudentResultDto> allResults;
            if (selectedWaveId > 0)
            {
                allResults = (await _examService.GetWaveAggregateResultsBatchAsync(new[] { selectedWaveId })).ToList();
            }
            else
            {
                var waveIdsToFetch = waves.Select(w => w.Id);
                allResults = (await _examService.GetWaveAggregateResultsBatchAsync(waveIdsToFetch)).ToList();
            }

            // Branch manager restriction
            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                using var conn = new SqlConnection(_connectionString);
                var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                if (allowedBranches != null && allowedBranches.Any())
                    allResults = allResults.Where(r => allowedBranches.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase))).ToList();
                else
                    allResults = new List<Exam.DTOs.WaveStudentResultDto>();
            }

            // Apply user branch filter
            if (branchId.HasValue && branchId.Value > 0)
            {
                var selectedBranch = branches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                if (selectedBranch != null)
                {
                    allResults = allResults.Where(r => string.Equals(r.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                }
            }

            return View(allResults);
        }

        [HttpGet]
        public async Task<IActionResult> GetStudentWaveDetails(string studentId, int waveId)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var student = await _userManager.FindByIdAsync(studentId);
            if (student == null) return NotFound("Student not found.");

            // 1. Get all exams in this wave
            var exams = (await conn.QueryAsync<dynamic>(@"
                SELECT 
                    e.Id AS ExamId,
                    e.Title AS ExamTitle,
                    e.TotalPoints,
                    e.TotalQuestionsToShow,
                    et.TypeName AS ExamType,
                    e.IsFinalExam
                FROM Exams e
                LEFT JOIN ExamTypes et ON e.ExamTypeId = et.Id
                WHERE e.WaveId = @WaveId
                ORDER BY e.Title", new { WaveId = waveId })).ToList();

            // 2. Get the student's latest attempts on these exams
            var attempts = (await conn.QueryAsync<dynamic>(@"
                WITH LatestAttempts AS (
                    SELECT 
                        uea.ExamId,
                        uea.Status,
                        ISNULL(uea.FinalScore, 0) AS FinalScore,
                        uea.Score AS Percentage,
                        uea.AttemptNumber,
                        uea.IsPassed,
                        uea.Id AS AttemptId,
                        ISNULL(uea.IsCheating, 0) AS IsCheating,
                        uea.OriginalFinalScore,
                        uea.OriginalScore,
                        ROW_NUMBER() OVER (PARTITION BY uea.ExamId ORDER BY uea.AttemptNumber DESC) AS rn
                    FROM UserExamAttempts uea
                    INNER JOIN Exams e ON e.Id = uea.ExamId
                    WHERE e.WaveId = @WaveId AND uea.UserId = @UserId
                )
                SELECT * FROM LatestAttempts WHERE rn = 1", 
                new { WaveId = waveId, UserId = studentId })).ToList();

            var roles = await _userManager.GetRolesAsync(student);
            string userRole = roles.FirstOrDefault() ?? "All";

            var examIds = exams.Select(e => (int)e.ExamId).ToList();
            var rules = new List<dynamic>();
            if (examIds.Any())
            {
                rules = (await conn.QueryAsync<dynamic>(@"
                    SELECT ExamId, EasyCount, MediumCount, HardCount, CategoryId, TargetRole 
                    FROM ExamGenerationRules 
                    WHERE ExamId IN @ExamIds", 
                    new { ExamIds = examIds })).ToList();
            }

            // Fetch seen question points for all attempts for this user in this wave
            var seenPointsList = new List<dynamic>();
            if (examIds.Any())
            {
                seenPointsList = (await conn.QueryAsync<dynamic>(@"
                    SELECT usq.AttemptId, SUM(q.Points) AS SeenPoints
                    FROM UserSeenQuestions usq
                    JOIN Questions q ON usq.QuestionId = q.Id
                    JOIN UserExamAttempts uea ON usq.AttemptId = uea.Id
                    WHERE uea.UserId = @UserId AND uea.ExamId IN @ExamIds
                    GROUP BY usq.AttemptId",
                    new { UserId = studentId, ExamIds = examIds })).ToList();
            }

            var attemptSeenPoints = seenPointsList.ToDictionary(
                x => (int)x.AttemptId,
                x => (decimal)x.SeenPoints
            );

            // Calculate MaxPoints per exam for this student
            var examMaxPoints = new Dictionary<int, decimal>();
            foreach (var exam in exams)
            {
                int examId = (int)exam.ExamId;
                bool isFinal = exam.IsFinalExam != null && (bool)exam.IsFinalExam;
                string typeName = exam.ExamType ?? "";
                
                var attempt = attempts.FirstOrDefault(a => (int)a.ExamId == examId);
                decimal? seenPoints = null;
                if (attempt != null)
                {
                    if (attemptSeenPoints.TryGetValue((int)attempt.AttemptId, out decimal sp))
                    {
                        seenPoints = sp;
                    }
                }

                decimal maxPoints = 0;
                if (seenPoints.HasValue && seenPoints.Value > 0)
                {
                    maxPoints = seenPoints.Value;
                }
                else
                {
                    // Calculate expected points from rules
                    var examRules = rules.Where(r => (int)r.ExamId == examId).ToList();
                    var matchingRules = examRules.Where(r => {
                        string target = (string)r.TargetRole;
                        if (target == "All") return true;
                        return string.Equals(target, userRole, StringComparison.OrdinalIgnoreCase) ||
                               userRole.ToLower().Contains(target.ToLower());
                    }).ToList();

                    if (matchingRules.Any())
                    {
                        decimal rulePoints = 0;
                        foreach (var rule in matchingRules)
                        {
                            int count = (int)rule.EasyCount + (int)rule.MediumCount + (int)rule.HardCount;
                            decimal catPoints = 1; // Default fallback
                            rulePoints += count * catPoints;
                        }
                        maxPoints = rulePoints;
                    }
                    else
                    {
                        int questionsToShow = exam.TotalQuestionsToShow != null ? (int)exam.TotalQuestionsToShow : 0;
                        if (questionsToShow > 0)
                        {
                            maxPoints = questionsToShow * 1.0m;
                        }
                        else
                        {
                            maxPoints = (decimal)(exam.TotalPoints ?? 0);
                        }
                    }

                    if (maxPoints <= 0)
                    {
                        maxPoints = 5.0m;
                    }
                }

                examMaxPoints[examId] = maxPoints;
            }

            // 3. Map them together
            bool isAdminUser = User.IsInRole("Admin");
            var details = new List<dynamic>();
            foreach (var exam in exams)
            {
                int examId = (int)exam.ExamId;
                var attempt = attempts.FirstOrDefault(a => (int)a.ExamId == examId);
                bool isCheat = attempt != null && ((bool)attempt.IsCheating || string.Equals((string)attempt.Status, "Cheating", StringComparison.OrdinalIgnoreCase));

                details.Add(new {
                    ExamId = examId,
                    ExamTitle = (string)exam.ExamTitle,
                    TotalPoints = examMaxPoints[examId],
                    Status = isCheat ? "Cheating" : (attempt != null ? (string)attempt.Status : "Not Started"),
                    FinalScore = isCheat ? 0m : (attempt != null ? (decimal)attempt.FinalScore : 0m),
                    Percentage = isCheat ? 0m : (attempt != null && attempt.Percentage != null ? (decimal)attempt.Percentage : 0m),
                    AttemptNumber = attempt != null ? (int)attempt.AttemptNumber : 0,
                    IsPassed = isCheat ? false : (attempt != null ? (bool?)attempt.IsPassed : null),
                    AttemptId = attempt != null ? (int?)attempt.AttemptId : null,
                    IsCheating = isCheat,
                    OriginalFinalScore = (isAdminUser && isCheat && attempt?.OriginalFinalScore != null) ? (decimal?)attempt.OriginalFinalScore : null,
                    OriginalPercentage = (isAdminUser && isCheat && attempt?.OriginalScore != null) ? (decimal?)attempt.OriginalScore : null,
                    WaveId = waveId
                });
            }

            ViewBag.IsAdmin = isAdminUser;
            ViewBag.StudentName = student.FullName ?? student.UserName;
            ViewBag.StudentId = studentId;
            ViewBag.WaveId = waveId;
            return PartialView("GetStudentWaveDetails", details);
        }

        [HttpGet]
        public async Task<IActionResult> LiveMonitor(
            int? branchId = null, int? shiftId = null, string roleName = null,
            string status = null, int? waveId = null, string date = null, int? examId = null)
        {
            // Load filter options
            var branches  = await _examService.GetAllBranchesAsync();
            var shifts    = await _examService.GetAllShiftsAsync();
            var waves     = await _examService.GetAllWavesAsync();
            var examTypes = await _examService.GetAllExamTypesAsync();

            var allExams = await _examService.GetAllExamsWithDetailsAsync();
            var weeklyExams = allExams.Where(e => !(e.ExamType ?? "").ToLower().Contains("wave")).ToList();

            using var conn = new SqlConnection(_connectionString);
            var roles = (await conn.QueryAsync<string>(
                "SELECT DISTINCT r.Name FROM AspNetRoles r " +
                "INNER JOIN AspNetUserRoles ur ON ur.RoleId = r.Id " +
                "WHERE r.Name NOT IN ('Admin','HR','Human Resources','Branch Manager','Reception','SoftSkills Specialist') " +
                "ORDER BY r.Name")).ToList();

            ViewBag.Branches  = branches;
            ViewBag.Shifts    = shifts;
            ViewBag.Waves     = waves;
            ViewBag.WeeklyExams = weeklyExams;
            ViewBag.ExamTypes = examTypes;
            ViewBag.Roles     = roles;
            ViewBag.SelectedBranchId = branchId;
            ViewBag.SelectedShiftId  = shiftId;
            ViewBag.SelectedRoleName = roleName;
            ViewBag.SelectedStatus   = status;
            ViewBag.SelectedWaveId   = waveId;
            ViewBag.SelectedDate     = date;
            ViewBag.SelectedExamId   = examId;

            // Summary stats
            ViewBag.TotalCount      = 0;
            ViewBag.InProgressCount = 0;
            ViewBag.CompletedCount  = 0;
            ViewBag.NotStartedCount = 0;

            return View(Enumerable.Empty<Exam.DTOs.LiveMonitorRowDto>());
        }

        [HttpGet]
        public async Task<IActionResult> ExportLiveMonitorToExcel(
            int? branchId = null, int? shiftId = null, string roleName = null,
            string status = null, int? waveId = null, string date = null, int? examId = null)
        {
            try
            {
                DateTime? parsedDate = null;
                if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var d))
                    parsedDate = d;

                var results = await _examService.GetLiveMonitorDataAsync(
                    branchId, shiftId, roleName, status, waveId, parsedDate, examId);

                using (var workbook = new XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Live Monitor");
                    var currentRow = 1;

                    string[] headers = { "Personnel", "User Code", "Branch", "Shift", "Role", "Exam", "Wave", "Status", "Start Time", "End Time", "Duration (Min)", "Score", "Total Points", "Percentage (%)", "Result" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#2A766F");
                        cell.Style.Font.FontColor = XLColor.White;
                    }

                    foreach (var item in results)
                    {
                        currentRow++;
                        worksheet.Cell(currentRow, 1).Value = item.StudentName;
                        worksheet.Cell(currentRow, 2).Value = item.UserCode;
                        worksheet.Cell(currentRow, 3).Value = item.BranchName ?? "--";
                        worksheet.Cell(currentRow, 4).Value = item.ShiftName ?? "--";
                        worksheet.Cell(currentRow, 5).Value = item.RoleName ?? "--";
                        worksheet.Cell(currentRow, 6).Value = item.ExamTitle;
                        worksheet.Cell(currentRow, 7).Value = item.WaveName ?? "--";
                        bool isCheatRow = string.Equals(item.Status, "Cheating", StringComparison.OrdinalIgnoreCase);
                        worksheet.Cell(currentRow, 8).Value = FormatExamAttemptStatusLabel(item.Status, isCheatRow);
                        worksheet.Cell(currentRow, 9).Value = item.StartTime.HasValue ? item.StartTime.Value.ToString("dd/MM/yyyy hh:mm tt") : "--";
                        worksheet.Cell(currentRow, 10).Value = item.EndTime.HasValue ? item.EndTime.Value.ToString("dd/MM/yyyy hh:mm tt") : "--";
                        worksheet.Cell(currentRow, 11).Value = item.DurationInMinutes;
                        worksheet.Cell(currentRow, 12).Value = isCheatRow ? 0m : item.FinalScore;
                        worksheet.Cell(currentRow, 13).Value = item.TotalPoints;
                        worksheet.Cell(currentRow, 14).Value = isCheatRow ? 0m : item.Percentage;

                        string resultStr = "--";
                        if (isCheatRow)
                        {
                            resultStr = "محاولة غش (CHEATING)";
                        }
                        else if (item.Status == "Completed" || item.Status == "Fail_Timeout" || (item.EndTime.HasValue && item.Status != "InProgress"))
                        {
                            resultStr = item.IsPassed == true ? "PASS" : "FAILED";
                        }
                        worksheet.Cell(currentRow, 15).Value = resultStr;
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Live_Monitor_Report_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return Content($"Error: {ex.Message}");
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetExamsByWaveId(int waveId)
        {
            using var conn = new SqlConnection(_connectionString);
            var exams = await conn.QueryAsync<dynamic>(
                "SELECT Id, Title FROM Exams WHERE WaveId = @WaveId AND IsActive = 1 ORDER BY Title",
                new { WaveId = waveId }
            );
            return Json(exams.Select(e => new { id = e.Id, title = e.Title }));
        }

        [HttpGet]
        public async Task<IActionResult> GetLiveMonitorData(
            int? branchId, int? shiftId, string roleName, string status,
            int? waveId, string date, int? examId)
        {
            DateTime? parsedDate = null;
            if (!string.IsNullOrWhiteSpace(date) && DateTime.TryParse(date, out var d))
                parsedDate = d;

            var results = await _examService.GetLiveMonitorDataAsync(
                branchId, shiftId, roleName, status, waveId, parsedDate, examId);

            return Json(results.Select(r => new {
                r.UserId, r.StudentName, r.StudentEmail, r.UserCode,
                r.RoleName, r.BranchName, r.ShiftName,
                r.ExamTitle, r.ExamType, r.WaveName,
                r.Status, r.FinalScore, r.TotalPoints, r.Percentage,
                startTime = r.StartTime?.ToString("dd/MM/yyyy HH:mm"),
                endTime   = r.EndTime?.ToString("dd/MM/yyyy HH:mm"),
                r.DurationInMinutes, r.AttemptNumber, r.IsPassed, r.CertificateCode
            }));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetLiveMonitorPaged()
        {
            var draw = Request.Form["draw"].FirstOrDefault();
            var startStr = Request.Form["start"].FirstOrDefault();
            var lengthStr = Request.Form["length"].FirstOrDefault();
            var searchValue = Request.Form["search[value]"].FirstOrDefault();
            var orderColumnIndex = Request.Form["order[0][column]"].FirstOrDefault();
            var orderDir = Request.Form["order[0][dir]"].FirstOrDefault();

            // Filters passed from form serialization
            var branchIdStr = Request.Form["branchId"].FirstOrDefault();
            var shiftIdStr = Request.Form["shiftId"].FirstOrDefault();
            var roleName = Request.Form["roleName"].FirstOrDefault();
            var status = Request.Form["status"].FirstOrDefault();
            var waveIdStr = Request.Form["waveId"].FirstOrDefault();
            var dateStr = Request.Form["date"].FirstOrDefault();
            var examIdStr = Request.Form["examId"].FirstOrDefault();

            try
            {
                int start = int.TryParse(startStr, out var s) ? s : 0;
                int length = int.TryParse(lengthStr, out var l) ? l : 10;

                int? shiftId = int.TryParse(shiftIdStr, out var sh) ? sh : null;
                int? waveId = int.TryParse(waveIdStr, out var w) ? w : null;
                int? examId = int.TryParse(examIdStr, out var ex) ? ex : null;

                DateTime? parsedDate = null;
                if (!string.IsNullOrWhiteSpace(dateStr) && DateTime.TryParse(dateStr, out var d))
                    parsedDate = d;

                var results = await _examService.GetLiveMonitorDataAsync(
                    null, shiftId, null, status, waveId, parsedDate, examId);

            // Branch security guard for Branch Manager & Branch Supervisor
            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                using var conn = new SqlConnection(_connectionString);
                var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                if (allowedBranches != null && allowedBranches.Any())
                {
                    results = results.Where(r => allowedBranches.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    results = Enumerable.Empty<Exam.DTOs.LiveMonitorRowDto>();
                }
            }

            // User branch filter (supports multi-select branch IDs or names)
            if (!string.IsNullOrWhiteSpace(branchIdStr))
            {
                var branchIdList = branchIdStr.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                              .Select(b => b.Trim().ToUpper())
                                              .Where(b => b != "0" && b != "ALL")
                                              .ToList();
                if (branchIdList.Any())
                {
                    using var conn = new SqlConnection(_connectionString);
                    var allBranches = await conn.QueryAsync<Exam.DTOs.BranchDto>("SELECT CAST(Id AS NVARCHAR(50)) AS Id, BranchName FROM Branches");
                    var matchedBranchNames = allBranches.Where(b => branchIdList.Contains(b.Id.ToUpper()) || branchIdList.Contains(b.BranchName.ToUpper()))
                                                        .Select(b => b.BranchName)
                                                        .ToList();
                    var searchNames = matchedBranchNames.Any() ? matchedBranchNames : branchIdList;
                    results = results.Where(r => !string.IsNullOrEmpty(r.BranchName) && searchNames.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                }
            }

            // User role filter (supports multi-select role names)
            if (!string.IsNullOrWhiteSpace(roleName))
            {
                var roleList = roleName.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                       .Select(r => r.Trim().ToUpper())
                                       .Where(r => r != "ALL" && !string.IsNullOrEmpty(r))
                                       .ToList();
                if (roleList.Any())
                {
                    results = results.Where(r => !string.IsNullOrEmpty(r.RoleName) && roleList.Contains(r.RoleName.ToUpper()));
                }
            }

            int totalRecords = results.Count();

            // Stats counts for cards (computed from the matches BEFORE search filter)
            int totalCount = totalRecords;
            int inProgressCount = results.Count(r => r.Status != null && r.Status.Equals("InProgress", StringComparison.OrdinalIgnoreCase));
            int completedCount = results.Count(r => r.Status != null && (r.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase) || r.Status.Equals("Fail_Timeout", StringComparison.OrdinalIgnoreCase)));
            int notStartedCount = results.Count(r => r.Status != null && r.Status.Equals("Not Started", StringComparison.OrdinalIgnoreCase));

            // Apply search
            if (!string.IsNullOrEmpty(searchValue))
            {
                var searchLower = searchValue.ToLower();
                results = results.Where(r =>
                    (r.StudentName ?? "").ToLower().Contains(searchLower) ||
                    (r.StudentEmail ?? "").ToLower().Contains(searchLower) ||
                    (r.UserCode ?? "").ToLower().Contains(searchLower) ||
                    (r.BranchName ?? "").ToLower().Contains(searchLower) ||
                    (r.ShiftName ?? "").ToLower().Contains(searchLower) ||
                    (r.ExamTitle ?? "").ToLower().Contains(searchLower) ||
                    (r.WaveName ?? "").ToLower().Contains(searchLower) ||
                    (r.Status ?? "").ToLower().Contains(searchLower)
                );
            }

            int filteredRecords = results.Count();

            // Apply sorting
            if (!string.IsNullOrEmpty(orderColumnIndex))
            {
                bool isAsc = orderDir == "asc";
                switch (orderColumnIndex)
                {
                    case "0":
                        results = isAsc ? results.OrderBy(r => r.StudentName) : results.OrderByDescending(r => r.StudentName);
                        break;
                    case "1":
                        results = isAsc ? results.OrderBy(r => r.BranchName) : results.OrderByDescending(r => r.BranchName);
                        break;
                    case "2":
                        results = isAsc ? results.OrderBy(r => r.ShiftName) : results.OrderByDescending(r => r.ShiftName);
                        break;
                    case "3":
                        results = isAsc ? results.OrderBy(r => r.RoleName) : results.OrderByDescending(r => r.RoleName);
                        break;
                    case "4":
                        results = isAsc ? results.OrderBy(r => r.ExamTitle) : results.OrderByDescending(r => r.ExamTitle);
                        break;
                    case "5":
                        results = isAsc ? results.OrderBy(r => r.WaveName) : results.OrderByDescending(r => r.WaveName);
                        break;
                    case "6":
                        results = isAsc ? results.OrderBy(r => r.Status) : results.OrderByDescending(r => r.Status);
                        break;
                    case "7":
                        results = isAsc ? results.OrderBy(r => r.StartTime) : results.OrderByDescending(r => r.StartTime);
                        break;
                    case "8":
                        results = isAsc ? results.OrderBy(r => r.EndTime) : results.OrderByDescending(r => r.EndTime);
                        break;
                    case "9":
                        results = isAsc ? results.OrderBy(r => r.DurationInMinutes) : results.OrderByDescending(r => r.DurationInMinutes);
                        break;
                    case "10":
                        results = isAsc ? results.OrderBy(r => r.Percentage) : results.OrderByDescending(r => r.Percentage);
                        break;
                    case "11":
                        results = isAsc ? results.OrderBy(r => r.IsPassed) : results.OrderByDescending(r => r.IsPassed);
                        break;
                }
            }

            var pagedResults = results.Skip(start).Take(length).ToList();

            var data = pagedResults.Select(r => new
            {
                userId = r.UserId,
                studentName = r.StudentName,
                studentEmail = r.StudentEmail,
                userCode = r.UserCode ?? "--",
                branchName = r.BranchName ?? "--",
                shiftName = r.ShiftName ?? "--",
                roleName = r.RoleName ?? "--",
                examTitle = r.ExamTitle,
                examType = r.ExamType,
                waveName = r.WaveName ?? "--",
                status = r.Status,
                finalScore = r.FinalScore,
                totalPoints = r.TotalPoints,
                percentage = r.Percentage,
                startTimeDate = r.StartTime?.ToString("dd/MM/yyyy") ?? "--",
                startTimeTime = r.StartTime?.ToString("hh:mm tt") ?? "",
                endTimeDate = r.EndTime?.ToString("dd/MM/yyyy") ?? "--",
                endTimeTime = r.EndTime?.ToString("hh:mm tt") ?? "",
                duration = r.DurationInMinutes,
                isPassed = r.IsPassed,
                certificateCode = r.CertificateCode,
                attemptId = r.AttemptId
            });

                return Json(new
                {
                    draw = draw,
                    recordsTotal = totalRecords,
                    recordsFiltered = filteredRecords,
                    totalCount = totalCount,
                    inProgressCount = inProgressCount,
                    completedCount = completedCount,
                    notStartedCount = notStartedCount,
                    data = data
                });
            }
            catch (Exception ex)
            {
                return Json(new
                {
                    draw = draw,
                    recordsTotal = 0,
                    recordsFiltered = 0,
                    totalCount = 0,
                    inProgressCount = 0,
                    completedCount = 0,
                    notStartedCount = 0,
                    data = new List<object>(),
                    error = ex.Message
                });
            }
        }

        [HttpGet]
        public async Task<IActionResult> WeeklyResults(int? examId, int? typeId = null, int? month = null, int? year = null)
        {
            return await Students(examId, typeId, month, year, "weekly");
        }

        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Items()
        {
            using var conn = new SqlConnection(_connectionString);
            var totalCount = await conn.ExecuteScalarAsync<int>(@"
                SELECT COUNT(1) FROM dbo.Items WITH (NOLOCK)
            ", commandTimeout: 60);
            ViewBag.TotalCount = totalCount;
            return View(new List<LocalItemDto>());
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> ResetAdminPasswordTemp()
        {
            using var conn = new SqlConnection(_connectionString);
            var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<object>();
            var newHash = hasher.HashPassword(new object(), "123456");
            await conn.ExecuteAsync("UPDATE AspNetUsers SET PasswordHash = @Hash WHERE Email = 'anasaladeep@gmail.com'", new { Hash = newHash });
            return Content("Admin password updated to 123456. Hash: " + newHash);
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> CheckPasswordTemp()
        {
            var adminAndHrEmails = new[]
            {
                "mohamedmeati893@gmail.com",
                "emanfawzy192000@gmail.com",
                "anasaladeep@gmail.com",
                "Reemalkhaligi1999@gmail.com",
                "ahmed45@gmail.com",
                "s3d.mo7amed@gmail.com",
                "amiraalaa17990@gmail.com"
            };

            var candidates = new[]
            {
                "123456", "12345678", "1234", "Password123!", "Admin123!", "admin", "12345", "123456789", "Aa123456", "P@ssword1"
            };

            var resultText = new System.Text.StringBuilder();
            resultText.AppendLine("Diagnostic Password Check for Admin and HR Accounts:");
            resultText.AppendLine("====================================================");

            foreach (var email in adminAndHrEmails)
            {
                var user = await _userManager.FindByEmailAsync(email);
                if (user == null)
                {
                    resultText.AppendLine($"User '{email}' not found.");
                    continue;
                }

                resultText.AppendLine($"User: {email} (Hash in DB: {user.PasswordHash})");
                bool foundMatch = false;

                foreach (var pwd in candidates)
                {
                    var checkResult = await _userManager.CheckPasswordAsync(user, pwd);
                    if (checkResult)
                    {
                        resultText.AppendLine($"  --> MATCH FOUND: Password is '{pwd}'");
                        foundMatch = true;
                        break;
                    }
                }

                if (!foundMatch)
                {
                    resultText.AppendLine("  --> No match found among common candidates.");
                }
                resultText.AppendLine("----------------------------------------------------");
            }

            return Content(resultText.ToString());
        }


        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetItemsPaged()
        {
            var draw = Request.Form["draw"].FirstOrDefault();
            var startStr = Request.Form["start"].FirstOrDefault();
            var lengthStr = Request.Form["length"].FirstOrDefault();
            var searchValue = Request.Form["search[value]"].FirstOrDefault()?.Trim();
            var orderColumnIndex = Request.Form["order[0][column]"].FirstOrDefault();
            var orderDir = Request.Form["order[0][dir]"].FirstOrDefault();

            // Column-specific filter parameters
            var filterColumn = Request.Form["filterColumn"].FirstOrDefault()?.Trim();
            var filterOp = Request.Form["filterOp"].FirstOrDefault()?.Trim();
            var filterValue = Request.Form["filterValue"].FirstOrDefault()?.Trim();
            var filterRulesJson = Request.Form["filterRules"].FirstOrDefault()?.Trim();

            int start = string.IsNullOrEmpty(startStr) ? 0 : int.Parse(startStr);
            int length = string.IsNullOrEmpty(lengthStr) ? 10 : int.Parse(lengthStr);

            using var conn = new SqlConnection(_connectionString);

            // Base SQL query
            string sqlBase = @"
                FROM dbo.Items WITH(NOLOCK)
                WHERE 1 = 1";

            var parameters = new DynamicParameters();
            int filterParamIndex = 0;

            // Collect filter rules
            var rules = new List<ItemColumnFilterRule>();

            // 1. JSON Multi-rules if provided
            if (!string.IsNullOrWhiteSpace(filterRulesJson))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<List<ItemColumnFilterRule>>(
                        filterRulesJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }
                    );
                    if (parsed != null)
                    {
                        rules.AddRange(parsed.Where(r => !string.IsNullOrWhiteSpace(r.Col) && !string.IsNullOrWhiteSpace(r.Val)));
                    }
                }
                catch { }
            }

            // 2. Primary / Quick column filter if provided
            if (!string.IsNullOrWhiteSpace(filterColumn) && filterColumn != "all")
            {
                var val = !string.IsNullOrWhiteSpace(filterValue) ? filterValue : searchValue;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    if (!rules.Any(r => string.Equals(r.Col, filterColumn, StringComparison.OrdinalIgnoreCase) && r.Val == val))
                    {
                        rules.Add(new ItemColumnFilterRule
                        {
                            Col = filterColumn,
                            Op = !string.IsNullOrWhiteSpace(filterOp) ? filterOp : "contains",
                            Val = val
                        });
                    }
                }
            }

            // Apply all column filter rules
            foreach (var rule in rules)
            {
                if (string.IsNullOrWhiteSpace(rule.Col)) continue;
                string colKey = rule.Col.Trim().ToLowerInvariant();
                string op = (rule.Op ?? "contains").Trim().ToLowerInvariant();
                string val = rule.Val?.Trim() ?? "";
                if (string.IsNullOrEmpty(val)) continue;

                filterParamIndex++;
                string pName = $"@pCol_{filterParamIndex}";

                switch (colKey)
                {
                    case "no_":
                    case "no":
                    case "itemno":
                    case "item_no":
                        if (op == "equals" || op == "=") { sqlBase += $" AND No_ = {pName}"; parameters.Add(pName, val); }
                        else if (op == "startswith") { sqlBase += $" AND No_ LIKE {pName}"; parameters.Add(pName, $"{val}%"); }
                        else if (op == "endswith") { sqlBase += $" AND No_ LIKE {pName}"; parameters.Add(pName, $"%{val}"); }
                        else { sqlBase += $" AND No_ LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "description":
                        if (op == "equals" || op == "=") { sqlBase += $" AND (Description = {pName} OR [Description 2] = {pName})"; parameters.Add(pName, val); }
                        else if (op == "startswith") { sqlBase += $" AND (Description LIKE {pName} OR [Description 2] LIKE {pName})"; parameters.Add(pName, $"{val}%"); }
                        else { sqlBase += $" AND (Description LIKE {pName} OR [Description 2] LIKE {pName})"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "activeingredient":
                    case "active_ingredient":
                        if (op == "equals" || op == "=") { sqlBase += $" AND [Active Ingredient] = {pName}"; parameters.Add(pName, val); }
                        else if (op == "startswith") { sqlBase += $" AND [Active Ingredient] LIKE {pName}"; parameters.Add(pName, $"{val}%"); }
                        else if (op == "endswith") { sqlBase += $" AND [Active Ingredient] LIKE {pName}"; parameters.Add(pName, $"%{val}"); }
                        else { sqlBase += $" AND [Active Ingredient] LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "manufacturer":
                    case "manufacturername":
                    case "manufacturer_name":
                        if (op == "equals" || op == "=") { sqlBase += $" AND [Manufacturer Name] = {pName}"; parameters.Add(pName, val); }
                        else { sqlBase += $" AND [Manufacturer Name] LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "productform":
                    case "formtype":
                    case "form_type":
                        if (op == "equals" || op == "=") { sqlBase += $" AND [Form Type] = {pName}"; parameters.Add(pName, val); }
                        else { sqlBase += $" AND [Form Type] LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "howtouse":
                    case "originalvendoritemno":
                    case "original_vendor_item_no":
                        if (op == "equals" || op == "=") { sqlBase += $" AND [Original Vendor Item No_] = {pName}"; parameters.Add(pName, val); }
                        else { sqlBase += $" AND [Original Vendor Item No_] LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "keyfeature":
                    case "blockreason":
                    case "block_reason":
                        if (op == "equals" || op == "=") { sqlBase += $" AND [Block Reason] = {pName}"; parameters.Add(pName, val); }
                        else { sqlBase += $" AND [Block Reason] LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        break;

                    case "unitprice":
                    case "unit_price":
                    case "price":
                        if (decimal.TryParse(val, out var decVal))
                        {
                            if (op == ">" || op == "gt") { sqlBase += $" AND [Unit Price] > {pName}"; parameters.Add(pName, decVal); }
                            else if (op == ">=" || op == "gte") { sqlBase += $" AND [Unit Price] >= {pName}"; parameters.Add(pName, decVal); }
                            else if (op == "<" || op == "lt") { sqlBase += $" AND [Unit Price] < {pName}"; parameters.Add(pName, decVal); }
                            else if (op == "<=" || op == "lte") { sqlBase += $" AND [Unit Price] <= {pName}"; parameters.Add(pName, decVal); }
                            else if (op == "equals" || op == "=") { sqlBase += $" AND [Unit Price] = {pName}"; parameters.Add(pName, decVal); }
                            else { sqlBase += $" AND CAST([Unit Price] AS NVARCHAR(50)) LIKE {pName}"; parameters.Add(pName, $"%{val}%"); }
                        }
                        else
                        {
                            sqlBase += $" AND CAST([Unit Price] AS NVARCHAR(50)) LIKE {pName}";
                            parameters.Add(pName, $"%{val}%");
                        }
                        break;

                    case "itemdefinition":
                    case "item_definition":
                        sqlBase += $" AND ([Item Definition] LIKE {pName} OR CustomDefinition LIKE {pName})";
                        parameters.Add(pName, $"%{val}%");
                        break;

                    case "storageinstructions":
                    case "storage_instructions":
                    case "storage":
                        sqlBase += $" AND [Storage Instructions] LIKE {pName}";
                        parameters.Add(pName, $"%{val}%");
                        break;

                    case "color":
                        sqlBase += $" AND Color LIKE {pName}";
                        parameters.Add(pName, $"%{val}%");
                        break;
                }
            }

            // Global search fallback (if searchValue is set and filterColumn is "all" or empty and no rules)
            if (!string.IsNullOrEmpty(searchValue) && (filterColumn == "all" || string.IsNullOrEmpty(filterColumn)) && rules.Count == 0)
            {
                sqlBase += " AND (No_ LIKE @Search OR Description LIKE @Search OR [Description 2] LIKE @Search OR [Item Definition] LIKE @Search OR CustomDefinition LIKE @Search OR Color LIKE @Search OR [Active Ingredient] LIKE @Search OR [Manufacturer Name] LIKE @Search OR [Form Type] LIKE @Search OR [Original Vendor Item No_] LIKE @Search OR [Block Reason] LIKE @Search)";
                parameters.Add("Search", $"%{searchValue}%");
            }

            // Get total count (without filters)
            int totalRecords = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.Items WITH(NOLOCK)", commandTimeout: 60);

            // Get filtered count
            int filteredRecords = await conn.ExecuteScalarAsync<int>($"SELECT COUNT(1) {sqlBase}", parameters, commandTimeout: 60);

            // Determine sort column
            string sortColumn = "[Last Date Modified]";
            if (orderColumnIndex == "0") sortColumn = "No_";
            else if (orderColumnIndex == "1") sortColumn = "Description";
            else if (orderColumnIndex == "2") sortColumn = "[Active Ingredient]";
            else if (orderColumnIndex == "3") sortColumn = "[Manufacturer Name]";
            else if (orderColumnIndex == "4") sortColumn = "[Form Type]";
            else if (orderColumnIndex == "5") sortColumn = "[Original Vendor Item No_]";
            else if (orderColumnIndex == "6") sortColumn = "[Block Reason]";
            else if (orderColumnIndex == "7") sortColumn = "[Unit Price]";
            else if (orderColumnIndex == "8") sortColumn = "[Item Definition]";
            else if (orderColumnIndex == "9") sortColumn = "[Storage Instructions]";
            else if (orderColumnIndex == "10") sortColumn = "[Incentive value]";
            else if (orderColumnIndex == "11") sortColumn = "Color";
            else if (orderColumnIndex == "12") sortColumn = "[Date Created]";
            else if (orderColumnIndex == "13") sortColumn = "[Last Date Modified]";
            else if (orderColumnIndex == "14") sortColumn = "LastSyncedAt";

            string sortDirection = (orderDir == "asc") ? "ASC" : "DESC";

            // Paginated query
            string sqlQuery = $@"
                SELECT
                    No_ AS No_,
                    Description AS Description,
                    [Description 2] AS Description2,
                    [Active Ingredient] AS ActiveIngredient,
                    [Manufacturer Name] AS ManufacturerName,
                    [Form Type] AS FormType,
                    [Original Vendor Item No_] AS OriginalVendorItemNo,
                    [Block Reason] AS BlockReason,
                    [Unit Price] AS UnitPrice,
                    [Storage Instructions] AS StorageInstructions,
                    [Incentive value] AS IncentiveValue,
                    Color AS Color,
                    [Item Definition] AS ItemDefinition,
                    [Date Created] AS DateCreated,
                    [Last Date Modified] AS LastDateModified,
                    LastSyncedAt AS LastSyncedAt,
                    ISNULL(IsCustomDefinition, 0) AS IsCustomDefinition,
                    CustomDefinition AS CustomDefinition
                {sqlBase}
                ORDER BY {sortColumn} {sortDirection}
                OFFSET @Start ROWS FETCH NEXT @Length ROWS ONLY";

            parameters.Add("Start", start);
            parameters.Add("Length", length);

            var items = await conn.QueryAsync<LocalItemDto>(sqlQuery, parameters, commandTimeout: 60);

            var dataList = new List<object>();
            foreach (var item in items)
            {
                dataList.Add(new {
                    no_ = item.No_ ?? "",
                    description = item.Description ?? "",
                    description2 = item.Description2 ?? "",
                    activeIngredient = item.ActiveIngredient ?? "",
                    manufacturerName = item.ManufacturerName ?? "",
                    productForm = item.FormType ?? "",
                    formType = item.FormType ?? "",
                    howToUse = item.OriginalVendorItemNo ?? "",
                    originalVendorItemNo = item.OriginalVendorItemNo ?? "",
                    keyFeature = item.BlockReason ?? "",
                    blockReason = item.BlockReason ?? "",
                    unitPrice = item.UnitPrice.HasValue ? item.UnitPrice.Value.ToString("N2") : "-",
                    itemDefinition = item.ItemDefinition ?? "",
                    storageInstructions = item.StorageInstructions ?? "",
                    incentiveValue = item.IncentiveValue ?? "",
                    color = item.Color ?? "",
                    dateCreated = item.DateCreated?.ToString("yyyy-MM-dd HH:mm") ?? "-",
                    lastDateModified = item.LastDateModified?.ToString("yyyy-MM-dd HH:mm") ?? "-",
                    lastSyncedAt = item.LastSyncedAt?.ToString("yyyy-MM-dd HH:mm") ?? "-",
                    isCustomDefinition = item.IsCustomDefinition,
                    customDefinition = item.CustomDefinition ?? ""
                });
            }

            return Json(new {
                draw = draw,
                recordsTotal = totalRecords,
                recordsFiltered = filteredRecords,
                data = dataList
            });
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> UpdateItemCustomDefinition([FromBody] CustomDefinitionRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.ItemNo))
            {
                return Json(new { success = false, message = "Invalid request payload." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.ExecuteAsync(@"
                UPDATE dbo.Items 
                SET IsCustomDefinition = @IsCustomDefinition,
                    CustomDefinition = @CustomDefinition
                WHERE No_ = @ItemNo",
                new { 
                    request.ItemNo, 
                    IsCustomDefinition = request.IsCustomDefinition ? 1 : 0, 
                    CustomDefinition = request.CustomDefinition ?? "" 
                });

            return Json(new { success = true, message = "Custom item definition updated successfully!" });
        }


        public class SyncItemsRequest
        {
            public string Password { get; set; } = "";
            public string? FromDate { get; set; }
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SyncItems([FromBody] SyncItemsRequest request)
        {
            if (request == null || request.Password != "123456")
            {
                return Json(new { success = false, message = "Incorrect password." });
            }

            try
            {
                var liveConnectionString = "Server=172.16.0.50;Database=Eltarshouby-Live;User Id=supercommerce;Password=sc@123456;TrustServerCertificate=True;Connection Timeout=60";
                
                using var liveConn = new SqlConnection(liveConnectionString);
                using var localConn = new SqlConnection(_connectionString);

                // 1. Check if we need full backfill of new ERP columns (Block Reason, Unit Price, Manufacturer Name, etc.)
                var missingNewFieldsCount = await localConn.QueryFirstOrDefaultAsync<int>(
                    "SELECT COUNT(*) FROM dbo.Items WHERE [Block Reason] IS NULL AND [Manufacturer Name] IS NULL AND [Unit Price] IS NULL"
                );

                bool requiresFullSync = missingNewFieldsCount > 1000;

                bool isCustomFromDate = false;
                DateTime? lastSyncDate = null;
                if (!requiresFullSync)
                {
                    if (!string.IsNullOrWhiteSpace(request.FromDate) &&
                        DateTime.TryParse(request.FromDate.Trim(), out var customFromDate))
                    {
                        lastSyncDate = customFromDate.Date;
                        isCustomFromDate = true;
                    }
                    else
                    {
                        lastSyncDate = await localConn.QueryFirstOrDefaultAsync<DateTime?>(
                            "SELECT MAX([Last Date Modified]) FROM dbo.Items WHERE [Block Reason] IS NOT NULL AND [Last Date Modified] <= GETDATE()"
                        );
                    }
                }

                const string combinedModifiedExpr = @"CASE
                            WHEN [Last Date Modified] IS NULL OR [Last Date Modified] <= '1754-01-01' THEN [Last Date Modified]
                            ELSE CAST(CAST([Last Date Modified] AS DATE) AS DATETIME) + CAST(CAST(ISNULL([Last Time Modified], '1754-01-01') AS TIME) AS DATETIME)
                        END";

                // 2. Query data from live database using SqlDataReader (stream directly)
                string selectQuery = $@"
                    SELECT 
                        No_ AS No_, 
                        Description AS Description, 
                        [Description 2] AS [Description 2], 
                        [Storage Instructions] AS [Storage Instructions], 
                        [Incentive value] AS [Incentive value], 
                        Color AS Color, 
                        [Item Definition] AS [Item Definition], 
                        [Date Created] AS [Date Created], 
                        {combinedModifiedExpr} AS [Last Date Modified],
                        [Active Ingredient] AS [Active Ingredient],
                        [Manufacturer Name] AS [Manufacturer Name],
                        [Form Type] AS [Form Type],
                        [Original Vendor Item No_] AS [Original Vendor Item No_],
                        [Block Reason] AS [Block Reason],
                        [Unit Price] AS [Unit Price]
                    FROM [Tarshobi-Live$Item] WITH (NOLOCK)
                ";

                if (lastSyncDate.HasValue)
                {
                    if (isCustomFromDate)
                    {
                        selectQuery += $" WHERE ({combinedModifiedExpr}) >= @LastSyncDate OR [Date Created] >= @LastSyncDate";
                    }
                    else
                    {
                        selectQuery += $" WHERE ({combinedModifiedExpr}) > @LastSyncDate OR [Date Created] > @LastSyncDate";
                    }
                }

                await liveConn.OpenAsync();
                using var liveCmd = new SqlCommand(selectQuery, liveConn);
                liveCmd.CommandTimeout = 300;
                if (lastSyncDate.HasValue)
                {
                    liveCmd.Parameters.AddWithValue("@LastSyncDate", isCustomFromDate ? lastSyncDate.Value.Date : lastSyncDate.Value);
                }

                using var reader = await liveCmd.ExecuteReaderAsync();

                // 3. Write to staging temp table
                await localConn.OpenAsync();
                
                using (var createTempCmd = new SqlCommand(@"
                    CREATE TABLE #Staging_Items (
                        No_ NVARCHAR(100) NOT NULL PRIMARY KEY,
                        Description NVARCHAR(1000) NULL,
                        [Description 2] NVARCHAR(2000) NULL,
                        [Storage Instructions] NVARCHAR(MAX) NULL,
                        [Incentive value] NVARCHAR(2000) NULL,
                        Color NVARCHAR(1000) NULL,
                        [Item Definition] NVARCHAR(MAX) NULL,
                        [Date Created] DATETIME NULL,
                        [Last Date Modified] DATETIME NULL,
                        [Active Ingredient] NVARCHAR(MAX) NULL,
                        [Manufacturer Name] NVARCHAR(500) NULL,
                        [Form Type] NVARCHAR(MAX) NULL,
                        [Original Vendor Item No_] NVARCHAR(MAX) NULL,
                        [Block Reason] NVARCHAR(MAX) NULL,
                        [Unit Price] DECIMAL(18,2) NULL
                    )
                ", localConn))
                {
                    await createTempCmd.ExecuteNonQueryAsync();
                }

                int totalSynced = 0;
                using (var bulkCopy = new SqlBulkCopy(localConn))
                {
                    bulkCopy.DestinationTableName = "#Staging_Items";
                    bulkCopy.BulkCopyTimeout = 300;
                    bulkCopy.BatchSize = 10000;
                    
                    bulkCopy.ColumnMappings.Add("No_", "No_");
                    bulkCopy.ColumnMappings.Add("Description", "Description");
                    bulkCopy.ColumnMappings.Add("Description 2", "Description 2");
                    bulkCopy.ColumnMappings.Add("Storage Instructions", "Storage Instructions");
                    bulkCopy.ColumnMappings.Add("Incentive value", "Incentive value");
                    bulkCopy.ColumnMappings.Add("Color", "Color");
                    bulkCopy.ColumnMappings.Add("Item Definition", "Item Definition");
                    bulkCopy.ColumnMappings.Add("Date Created", "Date Created");
                    bulkCopy.ColumnMappings.Add("Last Date Modified", "Last Date Modified");
                    bulkCopy.ColumnMappings.Add("Active Ingredient", "Active Ingredient");
                    bulkCopy.ColumnMappings.Add("Manufacturer Name", "Manufacturer Name");
                    bulkCopy.ColumnMappings.Add("Form Type", "Form Type");
                    bulkCopy.ColumnMappings.Add("Original Vendor Item No_", "Original Vendor Item No_");
                    bulkCopy.ColumnMappings.Add("Block Reason", "Block Reason");
                    bulkCopy.ColumnMappings.Add("Unit Price", "Unit Price");

                    await bulkCopy.WriteToServerAsync(reader);
                }

                using (var countCmd = new SqlCommand("SELECT COUNT(*) FROM #Staging_Items", localConn))
                {
                    totalSynced = (int)await countCmd.ExecuteScalarAsync();
                }

                if (totalSynced == 0)
                {
                    return Json(new { success = true, message = "Already up to date. No new changes found.", count = 0 });
                }

                // 4. Merge staging table into destination table
                int inserted = 0;
                int updated = 0;

                string mergeSql = @"
                    SELECT 
                        SUM(CASE WHEN target.No_ IS NULL THEN 1 ELSE 0 END) as InsertedCount,
                        SUM(CASE WHEN target.No_ IS NOT NULL THEN 1 ELSE 0 END) as UpdatedCount
                    FROM #Staging_Items source
                    LEFT JOIN dbo.Items target ON source.No_ = target.No_;

                    MERGE dbo.Items AS target
                    USING #Staging_Items AS source
                    ON (target.No_ = source.No_)
                    WHEN MATCHED THEN
                        UPDATE SET 
                            target.Description = source.Description,
                            target.[Description 2] = source.[Description 2],
                            target.[Storage Instructions] = source.[Storage Instructions],
                            target.[Incentive value] = source.[Incentive value],
                            target.Color = source.Color,
                            target.[Item Definition] = source.[Item Definition],
                            target.[Date Created] = source.[Date Created],
                            target.[Last Date Modified] = source.[Last Date Modified],
                            target.[Active Ingredient] = source.[Active Ingredient],
                            target.[Manufacturer Name] = source.[Manufacturer Name],
                            target.[Form Type] = source.[Form Type],
                            target.[Original Vendor Item No_] = source.[Original Vendor Item No_],
                            target.[Block Reason] = source.[Block Reason],
                            target.[Unit Price] = source.[Unit Price],
                            target.LastSyncedAt = GETDATE()
                    WHEN NOT MATCHED THEN
                        INSERT (No_, Description, [Description 2], [Storage Instructions], [Incentive value], Color, [Item Definition], [Date Created], [Last Date Modified], [Active Ingredient], [Manufacturer Name], [Form Type], [Original Vendor Item No_], [Block Reason], [Unit Price], LastSyncedAt)
                        VALUES (source.No_, source.Description, source.[Description 2], source.[Storage Instructions], source.[Incentive value], source.Color, source.[Item Definition], source.[Date Created], source.[Last Date Modified], source.[Active Ingredient], source.[Manufacturer Name], source.[Form Type], source.[Original Vendor Item No_], source.[Block Reason], source.[Unit Price], GETDATE());
                ";

                using (var mergeCmd = new SqlCommand(mergeSql, localConn))
                {
                    mergeCmd.CommandTimeout = 300;
                    using (var statsReader = await mergeCmd.ExecuteReaderAsync())
                    {
                        if (statsReader.Read())
                        {
                            inserted = statsReader.IsDBNull(0) ? 0 : statsReader.GetInt32(0);
                            updated = statsReader.IsDBNull(1) ? 0 : statsReader.GetInt32(1);
                        }
                    }
                }

                await SyncProductFormOptionsFromItemsAsync(localConn);

                return Json(new { 
                    success = true, 
                    message = $"Sync completed successfully! {inserted} items inserted, {updated} items updated.",
                    inserted,
                    updated
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error during sync: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetFilteredExams(int? typeId, int? month, int? year, string mode = "weekly")
        {
            if (mode == "cert")
            {
                var waves = (await _examService.GetAllWavesAsync()).ToList();

                if (year.HasValue && year.Value > 0)
                {
                    waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Year == year.Value).ToList();
                }
                if (month.HasValue && month.Value > 0)
                {
                    waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Month == month.Value).ToList();
                }

                var results = waves.Select(w => new {
                    id = w.Id,
                    title = w.StartDate.HasValue 
                        ? $"{w.WaveName.ToUpper()} ({w.StartDate.Value.ToString("MMM yyyy")})"
                        : w.WaveName.ToUpper(),
                    typeName = "TRAINING BATCHES"
                });
                return Json(results);
            }

            var exams = await _examService.GetActiveExamsForDropdownAsync(typeId, month, year);
            if (mode == "wavey")
            {
                exams = exams.Where(e => (e.TypeName ?? "").ToLower().Contains("wave") || (e.Title ?? "").ToLower().Contains("wave")).ToList();
            }
            else if (mode == "weekly")
            {
                // Always exclude wave exams from the weekly dropdown, regardless of role
                if (!typeId.HasValue || typeId.Value == 0)
                {
                    exams = exams.Where(e => !((e.TypeName ?? "").ToLower().Contains("wave") || (e.Title ?? "").ToLower().Contains("wave"))).ToList();
                }
            }
            var examResults = exams.Select(e => new {
                id = e.Id,
                title = !string.IsNullOrEmpty(e.WaveName)
                    ? $"{e.Title.ToUpper()} - {e.WaveName.ToUpper()} ({e.StartTime:MMM yyyy})"
                    : $"{e.Title.ToUpper()} ({e.StartTime:MMM yyyy})",
                typeName = e.TypeName
            });
            return Json(examResults);
        }

        [HttpPost]
        public async Task<IActionResult> SendFailEmails(int examId)
        {
            var results = await _examService.GetExamResultsByExamIdAsync(examId);
            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                if (currentUser != null && currentUser.BranchId.HasValue)
                {
                    using var conn = new SqlConnection(_connectionString);
                    var branchName = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT BranchName FROM Branches WHERE Id = @Id", 
                        new { Id = currentUser.BranchId.Value });
                        
                    if (!string.IsNullOrEmpty(branchName))
                    {
                        results = results.Where(r => string.Equals(r.BranchName, branchName, StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        results = Enumerable.Empty<Exam.DTOs.ExamResultRowDto>();
                    }
                }
                else
                {
                    results = Enumerable.Empty<Exam.DTOs.ExamResultRowDto>();
                }
            }
            var examInfo = await _examService.GetExamByIdAsync(examId);
            if (examInfo == null) return Json(new { success = false, message = "Exam not found" });

            var failedStudents = results.Where(r => r.Status.StartsWith("Completed") && r.IsPassed == false && !r.EmailSent).ToList();
            if(!failedStudents.Any()) return Json(new { success = false, message = "Ù„Ù… ÙŠØªÙ… Ø§Ù„Ø¹Ø«ÙˆØ± Ø¹Ù„Ù‰ Ø·Ù„Ø§Ø¨ Ø¬Ø¯Ø¯ ÙŠØ³ØªØ­Ù‚ÙˆÙ† Ø¥Ø´Ø¹Ø§Ø± Ø§Ù„Ø±Ø³ÙˆØ¨." });

            // Run in background to prevent UI timeout
            _ = Task.Run(async () => {
                foreach (var student in failedStudents)
                {
                    try {
                        string subject = $"Ø¥Ø´Ø¹Ø§Ø± Ø¨Ù†ØªÙŠØ¬Ø© Ø§Ù„Ø§Ø®ØªØ¨Ø§Ø±: {examInfo.Title}";
                        string htmlBody = $@"
                            <div dir='rtl' style='font-family: Arial, sans-serif; padding: 20px; color: #333;'>
                                <p>Ø¹Ø²ÙŠØ²ÙŠ <strong>{student.StudentName}</strong>ØŒ</p>
                                <p>Ù†Ø£Ø³Ù Ù„Ø¥Ø®Ø¨Ø§Ø±Ùƒ Ø¨Ø£Ù†Ùƒ Ù„Ù… ØªØ¬ØªØ² Ø§Ø®ØªØ¨Ø§Ø± <strong>{examInfo.Title}</strong>.</p>
                                <p>Ù†ØªÙŠØ¬ØªÙƒ ÙƒØ§Ù†Øª: <strong>{student.Score:0.00}%</strong></p>
                                <p>Ù†ØªÙ…Ù†Ù‰ Ù„Ùƒ Ø§Ù„ØªÙˆÙÙŠÙ‚ ÙÙŠ Ø§Ù„Ù…Ø­Ø§ÙˆÙ„Ø§Øª Ø§Ù„Ù‚Ø§Ø¯Ù…Ø©ØŒ ÙˆÙ„Ø§ ØªØªØ±Ø¯Ø¯ ÙÙŠ Ù…Ø±Ø§Ø¬Ø¹Ø© Ø§Ù„Ù…Ø§Ø¯Ø© Ø§Ù„Ø¹Ù„Ù…ÙŠØ© ÙˆØ¥Ø¹Ø§Ø¯Ø© Ø§Ù„Ù…Ø­Ø§ÙˆÙ„Ø© Ø¹Ù†Ø¯Ù…Ø§ ØªÙƒÙˆÙ† Ø¬Ø§Ù‡Ø²Ø§Ù‹.</p>
                                <br>
                                <p>Ù…Ø¹ Ø®Ø§Ù„Øµ Ø§Ù„ØªØ­ÙŠØ§ØªØŒ</p>
                                <p>Walid Tarshoubi Training Academy</p>
                            </div>";

                        await _emailSender.SendEmailAsync(student.StudentEmail, subject, htmlBody);
                        
                        using var conn = new SqlConnection(_connectionString);
                        await conn.ExecuteAsync("UPDATE UserExamAttempts SET EmailSent = 1 WHERE Id = @Id", new { Id = student.AttemptId });
                    } catch { /* Silent log or handle if needed */ }
                }
            });

            return Json(new { success = true, message = "ØªÙ… Ø¨Ø¯Ø¡ Ø¥Ø±Ø³Ø§Ù„ Ø¥Ø´Ø¹Ø§Ø±Ø§Øª Ø§Ù„Ø±Ø³ÙˆØ¨." });
        }



        [HttpGet]
        public async Task<IActionResult> GetResultReport(int attemptId)
        {
            var details = await _examService.GetResultReportAsync(attemptId);
            return PartialView("_ResultReport", details);
        }

        [HttpGet]
        public async Task<IActionResult> GetStudentExamReview(int examId, string studentId)
        {
            if (examId <= 0 || string.IsNullOrWhiteSpace(studentId))
                return BadRequest();

            var rows = await _examService.GetStudentExamReviewAsync(examId, studentId);
            ViewBag.ExamId = examId;
            ViewBag.StudentId = studentId;
            return PartialView("GetStudentExamReview", rows);
        }

        [HttpGet]
        public async Task<IActionResult> ExportStudentExamReviewToExcel(int examId, string studentId)
        {
            if (examId <= 0 || string.IsNullOrWhiteSpace(studentId))
                return BadRequest("Invalid request.");

            var rows = (await _examService.GetStudentExamReviewAsync(examId, studentId)).ToList();
            if (!rows.Any())
                return NotFound("No exam review records found for this student.");

            var student = await _userManager.FindByIdAsync(studentId);
            string studentName = student?.FullName ?? student?.UserName ?? "Student";
            string studentCode = student?.UserCode ?? "--";

            var exam = await _examService.GetExamByIdAsync(examId);
            string examTitle = exam?.Title ?? $"Exam_{examId}";

            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Exam Review");

            // Header info
            worksheet.Cell(1, 1).Value = "Exam:";
            worksheet.Cell(1, 2).Value = examTitle;
            worksheet.Cell(2, 1).Value = "Student:";
            worksheet.Cell(2, 2).Value = $"{studentName} ({studentCode})";

            worksheet.Range("A1:B2").Style.Font.Bold = true;

            // Table headers
            int rowIdx = 4;
            worksheet.Cell(rowIdx, 1).Value = "#";
            worksheet.Cell(rowIdx, 2).Value = "Question Text";
            worksheet.Cell(rowIdx, 3).Value = "Category";
            worksheet.Cell(rowIdx, 4).Value = "Difficulty";
            worksheet.Cell(rowIdx, 5).Value = "Points";
            worksheet.Cell(rowIdx, 6).Value = "Choices / Options";
            worksheet.Cell(rowIdx, 7).Value = "Student Answer";
            worksheet.Cell(rowIdx, 8).Value = "Correct Answer";
            worksheet.Cell(rowIdx, 9).Value = "Result";

            var headerRange = worksheet.Range(rowIdx, 1, rowIdx, 9);
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#059669");
            headerRange.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;

            var questions = rows
                .GroupBy(r => new { r.QuestionId, r.QuestionText, r.Points, r.QuestionType, r.Difficulty })
                .OrderBy(g => g.Key.QuestionId)
                .ToList();

            int qNum = 1;
            foreach (var q in questions)
            {
                rowIdx++;
                worksheet.Cell(rowIdx, 1).Value = qNum++;
                worksheet.Cell(rowIdx, 2).Value = q.Key.QuestionText;
                worksheet.Cell(rowIdx, 3).Value = q.Key.QuestionType;
                worksheet.Cell(rowIdx, 4).Value = q.Key.Difficulty == 3 ? "Hard" : (q.Key.Difficulty == 2 ? "Medium" : "Easy");
                worksheet.Cell(rowIdx, 5).Value = q.Key.Points;

                // Choices
                var choices = q.OrderBy(x => x.ChoiceId).ToList();
                string allChoices = string.Join(" | ", choices.Select(c => c.ChoiceText));
                worksheet.Cell(rowIdx, 6).Value = allChoices;

                var studentChoice = choices.FirstOrDefault(c => c.IsStudentSelection);
                worksheet.Cell(rowIdx, 7).Value = studentChoice?.ChoiceText ?? "(No Answer)";

                var correctChoice = choices.FirstOrDefault(c => c.IsRightAnswer);
                worksheet.Cell(rowIdx, 8).Value = correctChoice?.ChoiceText ?? "--";

                bool isCorrect = studentChoice != null && studentChoice.IsRightAnswer;
                worksheet.Cell(rowIdx, 9).Value = isCorrect ? "Correct" : "Wrong";
                if (isCorrect)
                {
                    worksheet.Cell(rowIdx, 9).Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#059669");
                    worksheet.Cell(rowIdx, 9).Style.Font.Bold = true;
                }
                else
                {
                    worksheet.Cell(rowIdx, 9).Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#DC2626");
                    worksheet.Cell(rowIdx, 9).Style.Font.Bold = true;
                }
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            string safeFileName = $"ExamReview_{studentCode}_{examId}_{DateTime.Now:yyyyMMdd}.xlsx";
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", safeFileName);
        }

        [HttpGet]
        public async Task<IActionResult> GetEligibleUsersForExam(int examId)
        {
            try
            {
                var exam = await _examService.GetExamByIdAsync(examId);
                if (exam == null) return NotFound("Exam not found");

                using var conn = new SqlConnection(_connectionString);
                
                // Optimized query: Uses standard Joins instead of heavy Outer Applies for better performance
                string sql = @"
                    SELECT 
                        U.Id, U.UserName, ISNULL(U.FullName, U.UserName) as FullName, U.Email, U.PhoneNumber as Phone, 
                        U.UserCode,
                        ISNULL(R_CTE.RoleNames, 'User') as RoleName,
                        ISNULL(W.WaveName, 'GLOBAL') as WaveName,
                        ISNULL(B.BranchName, 'N/A') as BranchName,
                        ISNULL(A.Status, '') as LastExamStatus,
                        CASE WHEN EA.Id IS NOT NULL THEN 1 ELSE 0 END AS IsAlreadyAssigned,
                        0 as AbsenceCount
                    FROM AspNetUsers U WITH(NOLOCK)
                    LEFT JOIN (
                        SELECT UR.UserId, STRING_AGG(R.Name, ', ') as RoleNames
                        FROM AspNetUserRoles UR WITH(NOLOCK)
                        JOIN AspNetRoles R WITH(NOLOCK) ON UR.RoleId = R.Id
                        GROUP BY UR.UserId
                    ) R_CTE ON U.Id = R_CTE.UserId
                    LEFT JOIN (
                        SELECT UW.UserId, TW.WaveName, TW.Id as WaveId,
                               ROW_NUMBER() OVER(PARTITION BY UW.UserId ORDER BY UW.Id DESC) as rn
                        FROM UserWaves UW
                        JOIN TrainingWaves TW ON UW.WaveId = TW.Id
                        WHERE UW.IsActive = 1
                    ) W ON U.Id = W.UserId AND W.rn = 1
                    LEFT JOIN Branches B WITH(NOLOCK) ON U.BranchId = B.Id
                    LEFT JOIN ExamAssignments EA WITH(NOLOCK) ON EA.StudentId = U.Id AND EA.ExamId = @ExamId
                    LEFT JOIN (
                        SELECT UserId, ExamId, Id, Status,
                               ROW_NUMBER() OVER(PARTITION BY UserId, ExamId ORDER BY StartTime DESC) as rn
                        FROM UserExamAttempts WITH(NOLOCK)
                    ) A ON A.UserId = U.Id AND A.ExamId = @ExamId AND A.rn = 1
                    WHERE U.IsActive = 1
                    AND NOT EXISTS (
                        SELECT 1 FROM AspNetUserRoles UR2 WITH(NOLOCK) 
                        JOIN AspNetRoles R2 WITH(NOLOCK) ON UR2.RoleId = R2.Id 
                        WHERE UR2.UserId = U.Id AND LOWER(R2.Name) IN ('admin', 'superadmin')
                    )
                    ";

                // If exam is wave-specific, restrict to that wave
                if (exam.WaveId > 0)
                {
                    sql += " AND EXISTS (SELECT 1 FROM dbo.UserWaves UW2 WHERE UW2.UserId = U.Id AND UW2.WaveId = @WaveId AND UW2.IsActive = 1)";
                }

                var users = await conn.QueryAsync<UserDto>(sql, new { ExamId = examId, WaveId = exam.WaveId });

                return Json(users);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, error = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> RemoveStudentFromExam(int examId, string studentId)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.ExecuteAsync("DELETE FROM ExamAssignments WHERE ExamId = @ExamId AND StudentId = @StudentId", new { ExamId = examId, StudentId = studentId });
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> RemoveAllStudentsFromExam(int examId)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            using var transaction = conn.BeginTransaction();
            try
            {
                // Only clear pending assignments for students who have NOT taken/started the exam (preserve all grades & attempts)
                int deleted = await conn.ExecuteAsync(@"
                    DELETE ea
                    FROM ExamAssignments ea
                    WHERE ea.ExamId = @ExamId
                      AND NOT EXISTS (
                          SELECT 1 FROM UserExamAttempts uea
                          WHERE uea.ExamId = ea.ExamId AND uea.UserId = ea.StudentId
                      )",
                    new { ExamId = examId }, transaction);

                transaction.Commit();
                return Json(new { success = true, message = $"Cleared {deleted} unattempted assignment(s). Existing grades and attempts were preserved." });
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                return StatusCode(500, new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> FlagAttemptAsCheating(int? attemptId = null, int? examId = null, string studentId = null, int? waveId = null, bool unflag = false)
        {
            try
            {
                var currentAdmin = User.Identity?.Name ?? "Admin";
                var (success, message) = await _examService.SetAttemptCheatingFlagAsync(
                    attemptId, examId, studentId, waveId, isCheating: !unflag, flaggedBy: currentAdmin);
                return Json(new { success, message });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> WipeStudentData(int examId, string studentId)
        {
            try
            {
                await _examService.WipeStudentExamDataAsync(examId, studentId);
                return Json(new { success = true, message = "Student data wiped successfully. You can now re-assign the exam." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> AssignExamToStudents(int examId, [FromBody] List<string> studentIds)
        {
            if (studentIds == null || !studentIds.Any())
            {
                return BadRequest("No students selected.");
            }

            try
            {
                var siteUrl = "http://41.33.149.186:5208";
                var assignedCount = await _examService.AssignExamToStudentsAsync(examId, studentIds, siteUrl);
                return Ok(new { AssignedCount = assignedCount });
            }
            catch (System.Exception ex)
            {
                return StatusCode(500, new { success = false, error = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ReassignExamToStudents(int examId, [FromBody] ReassignRequest request)
        {
            if (request.StudentIds == null || !request.StudentIds.Any()) return BadRequest("No students selected.");
            try
            {
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    if (currentUser != null && currentUser.BranchId.HasValue)
                    {
                        using var conn = new SqlConnection(_connectionString);
                        var validStudentIds = (await conn.QueryAsync<string>(
                            "SELECT Id FROM AspNetUsers WHERE Id IN @Ids AND BranchId = @BranchId",
                            new { Ids = request.StudentIds, BranchId = currentUser.BranchId.Value })
                        ).ToList();
                        
                        request.StudentIds = validStudentIds;
                        
                        if (!request.StudentIds.Any())
                        {
                            return Json(new { success = false, message = "No valid students in your branch selected." });
                        }
                    }
                    else
                    {
                        return Forbid();
                    }
                }
                var exam = await _examService.GetExamByIdAsync(examId);
                var siteLink = "http://41.33.149.186:5208";

                var distinctStudentIds = request.StudentIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
                if (!distinctStudentIds.Any())
                {
                    return Ok(new { success = true, count = 0 });
                }

                using (var conn = new SqlConnection(_connectionString))
                {
                    await conn.OpenAsync();

                    using (var transaction = conn.BeginTransaction())
                    {
                        try
                        {
                            foreach (var sid in distinctStudentIds)
                            {
                                var existingId = await conn.ExecuteScalarAsync<int?>(@"
                                    SELECT TOP 1 EA.Id FROM ExamAssignments EA
                                    WHERE EA.ExamId = @ExamId AND EA.StudentId = @StudentId
                                    AND NOT EXISTS (
                                        SELECT 1 FROM UserExamAttempts UA 
                                        WHERE UA.UserId = EA.StudentId AND UA.ExamId = EA.ExamId
                                        AND UA.AttemptDate >= ISNULL(EA.ScheduledStartTime, '2000-01-01')
                                        AND UA.[Status] IN ('Completed', 'Fail_Cheating', 'Fail_ProhibitedActions', 'Fail_Timeout', 'Fail_Abandoned')
                                    )
                                    ORDER BY EA.Id DESC", new { ExamId = examId, StudentId = sid }, transaction);

                                if (existingId.HasValue)
                                {
                                    await conn.ExecuteAsync(@"
                                        UPDATE ExamAssignments 
                                        SET ScheduledStartTime = @StartTime, ScheduledEndTime = @EndTime, IsEmailSent = 0
                                        WHERE Id = @Id", new { Id = existingId.Value, StartTime = request.StartTime, EndTime = request.EndTime }, transaction);
                                }
                                else
                                {
                                    var sql = @"
                                        INSERT INTO ExamAssignments (ExamId, StudentId, ScheduledStartTime, ScheduledEndTime, IsEmailSent)
                                        VALUES (@ExamId, @StudentId, @StartTime, @EndTime, 0)";
                                    await conn.ExecuteAsync(sql, new { ExamId = examId, StudentId = sid, StartTime = request.StartTime, EndTime = request.EndTime }, transaction);
                                }
                            }
                            transaction.Commit();
                        }
                        catch
                        {
                            transaction.Rollback();
                            throw;
                        }
                    }

                    // Send Email Notification in background using materialized user info
                    var users = (await conn.QueryAsync<UserDto>(
                        "SELECT Id, UserName, Email FROM AspNetUsers WHERE Id IN @Ids", new { Ids = distinctStudentIds }))
                        .ToList();

                    bool isWeeklyExam = false;
                    if (exam != null)
                    {
                        string examType = exam.ExamType ?? "";
                        isWeeklyExam = examType.ToLower().Contains("weekly") || !examType.ToLower().Contains("wave") || !exam.WaveId.HasValue;
                    }

                    if (!isWeeklyExam)
                    {
                        _ = Task.Run(async () =>
                        {
                            foreach (var user in users)
                            {
                                if (string.IsNullOrEmpty(user.Email)) continue;

                                var subject = $"🚨 Re-Assignment: {exam.Title}";
                                var body = $@"
                                    <div style='font-family: sans-serif; max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #eee; border-radius: 10px;'>
                                        <h2 style='color: #4f46e5;'>Exam Re-Assignment</h2>
                                        <p>Hello <b>{user.UserName}</b>,</p>
                                        <p>You have been reassigned the exam: <b style='color: #ef4444;'>{exam.Title}</b>.</p>
                                        <div style='background: #f8fafc; padding: 15px; border-radius: 8px; margin: 20px 0;'>
                                            <p style='margin: 0;'><b>New Window:</b></p>
                                            <p style='margin: 5px 0;'>Starts: {request.StartTime:yyyy-MM-dd HH:mm}</p>
                                            <p style='margin: 5px 0;'>Ends: {request.EndTime:yyyy-MM-dd HH:mm}</p>
                                        </div>
                                        <p>Please login to the portal to complete your assessment.</p>
                                        <a href='{siteLink}' style='display: inline-block; background: #4f46e5; color: white; padding: 12px 25px; text-decoration: none; border-radius: 5px; font-weight: bold;'>Login to Portal</a>
                                        <p style='margin-top: 30px; font-size: 12px; color: #64748b;'>Eltarshoubi Academy - Online Examination System</p>
                                    </div>";
                                
                                await _emailSender.SendEmailAsync(user.Email, subject, body);
                            }
                        });
                    }
                }
                return Ok(new { success = true, count = distinctStudentIds.Count });
            }
            catch (System.Exception ex)
            {
                return StatusCode(500, new { success = false, error = ex.Message });
            }
        }

        public class ReassignRequest
        {
            public List<string> StudentIds { get; set; }
            public DateTime StartTime { get; set; }
            public DateTime EndTime { get; set; }
        }



        [HttpPost]
        public async Task<IActionResult> GetWeeklyResultsPaged()
        {
            var draw = Request.Form["draw"].FirstOrDefault();
            var startStr = Request.Form["start"].FirstOrDefault();
            var lengthStr = Request.Form["length"].FirstOrDefault();
            var searchValue = Request.Form["search[value]"].FirstOrDefault();
            var orderColumnIndex = Request.Form["order[0][column]"].FirstOrDefault();
            var orderDir = Request.Form["order[0][dir]"].FirstOrDefault();
            var examIdStr = Request.Form["examId"].FirstOrDefault();
            var selectedBranchName = Request.Form["branchName"].FirstOrDefault();
            var statusFilter = Request.Form["status"].FirstOrDefault();

            int start = string.IsNullOrEmpty(startStr) ? 0 : int.Parse(startStr);
            int length = string.IsNullOrEmpty(lengthStr) ? 10 : int.Parse(lengthStr);
            int examId = string.IsNullOrEmpty(examIdStr) ? 0 : int.Parse(examIdStr);

            if (examId <= 0)
            {
                return Json(new { draw = draw, recordsTotal = 0, recordsFiltered = 0, data = new List<object>() });
            }

            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                using var conn = new SqlConnection(_connectionString);
                var examEndTime = await conn.QueryFirstOrDefaultAsync<DateTime?>(
                    "SELECT EndTime FROM Exams WHERE Id = @Id", 
                    new { Id = examId });

                if (examEndTime.HasValue && DateTime.Now < examEndTime.Value)
                {
                    return Json(new { 
                        draw = draw, 
                        recordsTotal = 0, 
                        recordsFiltered = 0, 
                        data = new List<object>(),
                        isComingSoon = true
                    });
                }
            }

            var results = await _examService.GetExamResultsByExamIdAsync(examId);

            // Apply Branch Manager filters if needed
            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                using var conn = new SqlConnection(_connectionString);
                var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);
                if (allowedBranches != null && allowedBranches.Any())
                {
                    results = results.Where(r => allowedBranches.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                }
                else
                {
                    results = Enumerable.Empty<Exam.DTOs.ExamResultRowDto>();
                }
            }

            // Apply user-selected branch dropdown filter if provided (supports multi-select)
            if (!string.IsNullOrWhiteSpace(selectedBranchName))
            {
                var branchList = selectedBranchName.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                                   .Select(b => b.Trim())
                                                   .Where(b => !b.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                                                   .ToList();
                if (branchList.Any())
                {
                    results = results.Where(r => branchList.Any(b => string.Equals(r.BranchName, b, StringComparison.OrdinalIgnoreCase)));
                }
            }

            int totalRecords = results.Count();

            // Apply Status filter if provided
            results = FilterExamResultsByStatus(results, statusFilter);

            // Apply Search filter
            if (!string.IsNullOrEmpty(searchValue))
            {
                var searchLower = searchValue.ToLower();
                results = results.Where(r => 
                    (r.StudentName ?? "").ToLower().Contains(searchLower) ||
                    (r.StudentEmail ?? "").ToLower().Contains(searchLower) ||
                    (r.UserCode ?? "").ToLower().Contains(searchLower) ||
                    (r.BranchName ?? "").ToLower().Contains(searchLower) ||
                    (r.Status ?? "").ToLower().Contains(searchLower)
                );
            }

            int filteredRecords = results.Count();

            // Apply Sorting
            if (!string.IsNullOrEmpty(orderColumnIndex))
            {
                bool isAsc = orderDir == "asc";
                switch (orderColumnIndex)
                {
                    case "0": // Personnel Node (StudentName)
                        results = isAsc ? results.OrderBy(r => r.StudentName) : results.OrderByDescending(r => r.StudentName);
                        break;
                    case "1": // Email Address
                        results = isAsc ? results.OrderBy(r => r.StudentEmail) : results.OrderByDescending(r => r.StudentEmail);
                        break;
                    case "2": // Branch
                        results = isAsc ? results.OrderBy(r => r.BranchName) : results.OrderByDescending(r => r.BranchName);
                        break;
                    case "3": // Status
                        results = isAsc ? results.OrderBy(r => r.Status) : results.OrderByDescending(r => r.Status);
                        break;
                    case "4": // Start Time
                        results = isAsc ? results.OrderBy(r => r.ActualStartTime) : results.OrderByDescending(r => r.ActualStartTime);
                        break;
                    case "5": // Finish Time
                        results = isAsc ? results.OrderBy(r => r.ActualEndTime) : results.OrderByDescending(r => r.ActualEndTime);
                        break;
                    case "6": // Time (M) (Duration)
                        results = isAsc ? results.OrderBy(r => r.DurationInMinutes) : results.OrderByDescending(r => r.DurationInMinutes);
                        break;
                    case "7": // Score (Percentage)
                        results = isAsc ? results.OrderBy(r => r.Score) : results.OrderByDescending(r => r.Score);
                        break;
                    case "8": // User Code
                        results = isAsc ? results.OrderBy(r => r.UserCode) : results.OrderByDescending(r => r.UserCode);
                        break;
                }
            }

            // Pagination
            var pagedResults = results.Skip(start).Take(length).ToList();

            // Map results to DataTable-friendly DTO/Anonymous objects
            bool isAdminUser = User.IsInRole("Admin");
            var data = pagedResults.Select(r =>
            {
                bool isCheat = r.IsCheating || string.Equals(r.Status, "Cheating", StringComparison.OrdinalIgnoreCase);
                bool isFailStatus = !isCheat && (
                    (r.Status ?? "").StartsWith("Fail_", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.Status, "Failed", StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(r.Status, "Completed", StringComparison.OrdinalIgnoreCase) && r.IsPassed == false));

                return new
                {
                    id = r.Id,
                    attemptId = r.AttemptId,
                    studentName = r.StudentName,
                    studentEmail = r.StudentEmail,
                    branchName = r.BranchName ?? "--",
                    status = isCheat ? "Cheating" : r.Status,
                    examType = r.ExamType,
                    actualStartTimeDate = r.ActualStartTime?.ToString("dd/MM/yyyy") ?? "",
                    actualStartTimeTime = r.ActualStartTime?.ToString("hh:mm tt") ?? "--",
                    actualEndTimeDate = r.ActualEndTime?.ToString("dd/MM/yyyy") ?? "",
                    actualEndTimeTime = r.ActualEndTime?.ToString("hh:mm tt") ?? "--",
                    duration = r.DurationInMinutes > 0 ? $"{r.DurationInMinutes} min" : "--",
                    scoreDisplay = $"{(isCheat ? 0m : r.FinalScore).ToString("0.##")} / {r.TotalScoreAvailable.ToString("0")}",
                    scorePercent = isCheat ? "0.0% — محاولة غش" : $"{r.Score.ToString("0.0")}% Achievement",
                    isCheating = isCheat,
                    isFailed = isFailStatus,
                    originalScoreDisplay = (isAdminUser && isCheat && r.OriginalFinalScore.HasValue)
                        ? $"{r.OriginalFinalScore.Value.ToString("0.##")} / {r.TotalScoreAvailable.ToString("0")}"
                        : null,
                    originalScorePercent = (isAdminUser && isCheat && r.OriginalScore.HasValue)
                        ? $"{r.OriginalScore.Value.ToString("0.0")}%"
                        : null,
                    userCode = r.UserCode ?? "--",
                    isAdmin = isAdminUser
                };
            });

            return Json(new
            {
                draw = draw,
                recordsTotal = totalRecords,
                recordsFiltered = filteredRecords,
                data = data
            });
        }

        public async Task<IActionResult> AllUsers()
        {
            var allRoles = await _examService.GetAllRolesAsync();
            // English-only Role Filter
            ViewBag.Roles = allRoles.Where(r => !System.Text.RegularExpressions.Regex.IsMatch(r.RoleName, @"\p{IsArabic}") && !r.RoleName.Contains("صيدلي") && !r.RoleName.Contains("مساعد")).ToList();

            using var conn = new SqlConnection(_connectionString);
            var shiftsSql = @"
                SELECT 
                    s.Id, 
                    s.ShiftName, 
                    s.StartTime, 
                    s.EndTime,
                    (SELECT COUNT(1) FROM AspNetUsers u WITH (NOLOCK) WHERE u.ShiftId = s.Id) AS AssignedUsersCount,
                    sg.Id AS GroupId,
                    sg.GroupName,
                    sg.ColorCode AS GroupColor
                FROM Shifts s WITH (NOLOCK)
                LEFT JOIN ShiftGroupItems sgi WITH (NOLOCK) ON s.Id = sgi.ShiftId
                LEFT JOIN ShiftGroups sg WITH (NOLOCK) ON sgi.GroupId = sg.Id
                ORDER BY s.StartTime ASC";
            ViewBag.Shifts = (await conn.QueryAsync<ShiftDto>(shiftsSql)).ToList();

            var groupsSql = @"
                SELECT sg.Id, sg.GroupName, sg.Description, sg.ColorCode,
                       COUNT(sgi.ShiftId) AS ShiftsCount
                FROM ShiftGroups sg WITH (NOLOCK)
                LEFT JOIN ShiftGroupItems sgi WITH (NOLOCK) ON sg.Id = sgi.GroupId
                GROUP BY sg.Id, sg.GroupName, sg.Description, sg.ColorCode
                ORDER BY sg.Id";
            ViewBag.ShiftGroups = (await conn.QueryAsync<ShiftGroupDto>(groupsSql)).ToList();

            ViewBag.Branches = await _examService.GetAllBranchesAsync();
            ViewBag.Departments = await _examService.GetAllDepartmentsAsync();

            var activeWeeklyExams = (await conn.QueryAsync<dynamic>(@"
                SELECT E.Id, E.Title, E.StartTime, E.EndTime, E.DurationInMinutes,
                       CASE WHEN E.EndTime IS NULL OR E.EndTime >= GETDATE() THEN 1 ELSE 0 END AS IsLiveWindow
                FROM Exams E WITH(NOLOCK)
                LEFT JOIN ExamTypes ET WITH(NOLOCK) ON E.ExamTypeId = ET.Id
                WHERE E.IsActive = 1
                  AND ISNULL(E.IsQuiz, 0) = 0
                  AND (E.WaveId IS NULL OR E.WaveId <= 0)
                  AND (ET.TypeName IS NULL OR LOWER(ET.TypeName) NOT LIKE '%wave%')
                  AND (E.EndTime IS NULL OR E.EndTime >= DATEADD(day, -7, GETDATE()))
                ORDER BY CASE WHEN E.EndTime IS NULL OR E.EndTime >= GETDATE() THEN 0 ELSE 1 END, E.StartTime DESC, E.Id DESC")).ToList();
            ViewBag.ActiveWeeklyExams = activeWeeklyExams;

            var currentUser = await _userManager.GetUserAsync(User);
            var userRoles = currentUser != null ? (await _userManager.GetRolesAsync(currentUser)).ToList() : new List<string>();
            bool isAdmin = User.IsInRole("Admin");
            ViewBag.IsAdmin = isAdmin;

            ViewBag.CanEditProfile = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "UpdateUserProfile"));
            ViewBag.CanEditShift = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "UpdateUserShift"));
            ViewBag.CanEditDepartment = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "UpdateUserDepartment"));
            ViewBag.CanChangeRole = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "UpdateUserRole"));
            ViewBag.CanResetPassword = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "ResetUserPassword"));
            ViewBag.CanSendMessage = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "SendCustomEmail"));
            ViewBag.CanDeleteUser = isAdmin || (currentUser != null && (await _examService.HasPermissionAsync(userRoles, "Admin", "DeleteUser") || await _examService.HasPermissionAsync(userRoles, "Admin", "DeleteUserPermanently")));
            ViewBag.CanToggleStatus = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "DeactivateUser"));
            ViewBag.CanCreateUser = isAdmin || (currentUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "AddUser"));

            return View(Enumerable.Empty<Exam.DTOs.UserWithRoleDto>());
        }

        [HttpPost]
        public async Task<IActionResult> GetUsersPaged()
        {
            // Read DataTable parameters
            var draw = Request.Form["draw"].FirstOrDefault();
            var startStr = Request.Form["start"].FirstOrDefault();
            var lengthStr = Request.Form["length"].FirstOrDefault();
            var searchValue = Request.Form["search[value]"].FirstOrDefault();
            var orderColumnIndex = Request.Form["order[0][column]"].FirstOrDefault();
            var orderDir = Request.Form["order[0][dir]"].FirstOrDefault();

            // Custom filters
            var classification = Request.Form["classification"].FirstOrDefault();
            var branchName = Request.Form["branchName"].FirstOrDefault();
            var department = Request.Form["department"].FirstOrDefault();
            var shift = Request.Form["shift"].FirstOrDefault();
            var shiftGroup = Request.Form["shiftGroup"].FirstOrDefault();
            var status = Request.Form["status"].FirstOrDefault();

            int start = string.IsNullOrEmpty(startStr) ? 0 : int.Parse(startStr);
            int length = string.IsNullOrEmpty(lengthStr) ? 10 : int.Parse(lengthStr);

            using var conn = new SqlConnection(_connectionString);

            var currentUser = await _userManager.GetUserAsync(User);
            var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);

            // Base SQL query
            string sqlBase = @"
FROM dbo.AspNetUsers U WITH(NOLOCK)
OUTER APPLY (
    SELECT TOP 1 R2.Id, R2.Name
    FROM dbo.AspNetUserRoles UR2 WITH(NOLOCK)
    INNER JOIN dbo.AspNetRoles R2 WITH(NOLOCK) ON UR2.RoleId = R2.Id
    WHERE UR2.UserId = U.Id
    ORDER BY CASE WHEN R2.Name IN ('Pharmacist', 'Assistant') THEN 0 ELSE 1 END, R2.Name DESC
) R
LEFT JOIN dbo.Shifts S WITH(NOLOCK) ON S.Id = U.ShiftId
LEFT JOIN dbo.Branches B WITH(NOLOCK) ON U.BranchId = B.Id
LEFT JOIN dbo.Departments D WITH(NOLOCK) ON U.DepartmentId = D.Id
WHERE 1 = 1";

            var parameters = new DynamicParameters();

            // Enforce branch access security for Branch Managers and Branch Supervisors
            if (allowedBranches != null)
            {
                if (!allowedBranches.Any())
                {
                    sqlBase += " AND 1 = 0";
                }
                else
                {
                    sqlBase += " AND UPPER(B.BranchName) IN @AllowedBranches";
                    parameters.Add("AllowedBranches", allowedBranches.Select(b => b.ToUpper()).ToList());
                }
            }

            if (!string.IsNullOrEmpty(searchValue))
            {
                sqlBase += " AND (U.UserName LIKE @Search OR U.FullName LIKE @Search OR U.Email LIKE @Search OR U.UserCode LIKE @Search)";
                parameters.Add("Search", $"%{searchValue}%");
            }

            if (!string.IsNullOrEmpty(classification))
            {
                var classList = classification.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                               .Select(c => c.Trim().ToUpper())
                                               .Where(c => c != "ALL")
                                               .ToList();
                if (classList.Any())
                {
                    sqlBase += " AND EXISTS (SELECT 1 FROM dbo.AspNetUserRoles UR3 WITH(NOLOCK) INNER JOIN dbo.AspNetRoles R3 WITH(NOLOCK) ON UR3.RoleId = R3.Id WHERE UR3.UserId = U.Id AND UPPER(R3.Name) IN @Classifications)";
                    parameters.Add("Classifications", classList);
                }
            }

            if (!string.IsNullOrEmpty(branchName))
            {
                var branchList = branchName.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                           .Select(b => b.Trim().ToUpper())
                                           .Where(b => b != "ALL")
                                           .ToList();

                if (branchList.Any())
                {
                    bool hasGlobal = branchList.Contains("GLOBAL");
                    var nonGlobal = branchList.Where(b => b != "GLOBAL").ToList();

                    if (hasGlobal && nonGlobal.Any())
                    {
                        sqlBase += " AND (B.BranchName IS NULL OR B.BranchName = '' OR UPPER(B.BranchName) IN @BranchList)";
                        parameters.Add("BranchList", nonGlobal);
                    }
                    else if (hasGlobal)
                    {
                        sqlBase += " AND (B.BranchName IS NULL OR B.BranchName = '')";
                    }
                    else
                    {
                        sqlBase += " AND UPPER(B.BranchName) IN @BranchList";
                        parameters.Add("BranchList", nonGlobal);
                    }
                }
            }

            if (!string.IsNullOrEmpty(department))
            {
                var deptList = department.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                         .Select(d => d.Trim().ToUpper())
                                         .Where(d => d != "ALL")
                                         .ToList();
                if (deptList.Any())
                {
                    bool hasUnassigned = deptList.Contains("UNASSIGNED") || deptList.Contains("NONE") || deptList.Contains("بدون قسم");
                    var namedDepts = deptList.Where(d => d != "UNASSIGNED" && d != "NONE" && d != "بدون قسم").ToList();

                    if (hasUnassigned && namedDepts.Any())
                    {
                        sqlBase += " AND (U.DepartmentId IS NULL OR UPPER(D.Name) IN @DeptList OR UPPER(D.Code) IN @DeptList)";
                        parameters.Add("DeptList", namedDepts);
                    }
                    else if (hasUnassigned)
                    {
                        sqlBase += " AND U.DepartmentId IS NULL";
                    }
                    else
                    {
                        sqlBase += " AND (UPPER(D.Name) IN @DeptList OR UPPER(D.Code) IN @DeptList)";
                        parameters.Add("DeptList", namedDepts);
                    }
                }
            }

            if (!string.IsNullOrEmpty(shiftGroup))
            {
                var groupList = shiftGroup.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                          .Select(g => g.Trim())
                                          .Where(g => !string.Equals(g, "ALL", StringComparison.OrdinalIgnoreCase))
                                          .ToList();
                if (groupList.Any())
                {
                    bool hasUnassignedGroup = groupList.Any(g => g.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) || g.Equals("NONE", StringComparison.OrdinalIgnoreCase) || g.Contains("بدون"));
                    var namedOrIdGroups = groupList.Where(g => !g.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) && !g.Equals("NONE", StringComparison.OrdinalIgnoreCase) && !g.Contains("بدون")).ToList();

                    var groupIds = namedOrIdGroups.Where(g => int.TryParse(g, out _)).Select(int.Parse).ToList();
                    var groupNames = namedOrIdGroups.Where(g => !int.TryParse(g, out _)).Select(g => g.ToUpper()).ToList();

                    var groupConditions = new List<string>();
                    if (groupIds.Any() || groupNames.Any())
                    {
                        var conds = new List<string>();
                        if (groupIds.Any()) conds.Add("sg.Id IN @ShiftGroupIds");
                        if (groupNames.Any()) conds.Add("UPPER(sg.GroupName) IN @ShiftGroupNames");

                        groupConditions.Add($@"EXISTS (
                            SELECT 1 FROM dbo.ShiftGroupItems sgi WITH (NOLOCK)
                            JOIN dbo.ShiftGroups sg WITH (NOLOCK) ON sgi.GroupId = sg.Id
                            WHERE sgi.ShiftId = U.ShiftId AND ({string.Join(" OR ", conds)})
                        )");
                        if (groupIds.Any()) parameters.Add("ShiftGroupIds", groupIds);
                        if (groupNames.Any()) parameters.Add("ShiftGroupNames", groupNames);
                    }

                    if (hasUnassignedGroup)
                    {
                        groupConditions.Add("(U.ShiftId IS NULL OR NOT EXISTS (SELECT 1 FROM dbo.ShiftGroupItems sgi WITH (NOLOCK) WHERE sgi.ShiftId = U.ShiftId))");
                    }

                    if (groupConditions.Any())
                    {
                        sqlBase += $" AND ({string.Join(" OR ", groupConditions)})";
                    }
                }
            }

            if (!string.IsNullOrEmpty(shift))
            {
                var shiftList = shift.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                     .Select(s => s.Trim())
                                     .Where(s => !string.Equals(s, "ALL", StringComparison.OrdinalIgnoreCase))
                                     .ToList();
                if (shiftList.Any())
                {
                    bool hasUnassignedShift = shiftList.Any(s => s.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) || s.Equals("NONE", StringComparison.OrdinalIgnoreCase) || s.Equals("0") || s.Contains("بدون"));
                    var namedOrIdShifts = shiftList.Where(s => !s.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) && !s.Equals("NONE", StringComparison.OrdinalIgnoreCase) && !s.Equals("0") && !s.Contains("بدون")).ToList();

                    var shiftIds = namedOrIdShifts.Where(s => int.TryParse(s, out _)).Select(int.Parse).ToList();
                    var shiftNames = namedOrIdShifts.Where(s => !int.TryParse(s, out _)).Select(s => s.ToUpper()).ToList();

                    var shiftConditions = new List<string>();
                    if (shiftIds.Any() || shiftNames.Any())
                    {
                        var conds = new List<string>();
                        if (shiftIds.Any()) conds.Add("U.ShiftId IN @ShiftIds");
                        if (shiftNames.Any()) conds.Add("UPPER(S.ShiftName) IN @ShiftNames");
                        shiftConditions.Add($"({string.Join(" OR ", conds)})");

                        if (shiftIds.Any()) parameters.Add("ShiftIds", shiftIds);
                        if (shiftNames.Any()) parameters.Add("ShiftNames", shiftNames);
                    }

                    if (hasUnassignedShift)
                    {
                        shiftConditions.Add("(U.ShiftId IS NULL OR U.ShiftId = 0)");
                    }

                    if (shiftConditions.Any())
                    {
                        sqlBase += $" AND ({string.Join(" OR ", shiftConditions)})";
                    }
                }
            }

            if (!string.IsNullOrEmpty(status))
            {
                var statusList = status.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                       .Select(s => s.Trim().ToUpperInvariant())
                                       .Where(s => s != "ALL")
                                       .Distinct()
                                       .ToList();
                bool wantActive = statusList.Contains("ACTIVE") || statusList.Contains("1") || statusList.Contains("TRUE");
                bool wantInactive = statusList.Contains("INACTIVE") || statusList.Contains("0") || statusList.Contains("FALSE");

                if (wantActive && !wantInactive)
                {
                    sqlBase += " AND ISNULL(U.IsActive, 1) = 1";
                }
                else if (wantInactive && !wantActive)
                {
                    sqlBase += " AND ISNULL(U.IsActive, 1) = 0";
                }
            }

            // Get total count (without filters)
            int totalRecords = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.AspNetUsers U WITH(NOLOCK)");

            // Get filtered count
            int filteredRecords = await conn.ExecuteScalarAsync<int>($"SELECT COUNT(1) {sqlBase}", parameters);

            bool isAdmin = User.IsInRole("Admin");

            // Determine sort column
            string sortColumn = "U.UserName";
            if (orderColumnIndex == "0") sortColumn = "U.UserName";
            else if (orderColumnIndex == "1") sortColumn = "U.Email";
            else if (orderColumnIndex == "2") sortColumn = "B.BranchName";
            else if (orderColumnIndex == "3") sortColumn = "ISNULL(U.IsActive, 1)";
            else if (orderColumnIndex == "4") sortColumn = "U.UserCode";
            else if (orderColumnIndex == "5") sortColumn = "R.Name";
            else if (orderColumnIndex == "6") sortColumn = "S.ShiftName";
            else if (orderColumnIndex == "7") sortColumn = "D.Name";
            else if (orderColumnIndex == "8" && isAdmin) sortColumn = "COALESCE(U.UpdatedAt, U.CreatedAt)";

            string sortDirection = (orderDir == "desc") ? "DESC" : "ASC";

            // Paginated query
            string sqlQuery = $@"
SELECT
    U.Id,
    U.UserName,
    U.FullName,
    U.Email,
    U.PhoneNumber AS Phone,
    U.UserCode AS Code,
    B.Id AS BranchId,
    B.BranchName,
    U.ShiftId AS ShiftId,
    S.StartTime,
    S.EndTime,
    S.ShiftName,
    U.DepartmentId,
    D.Name AS DepartmentName,
    D.Code AS DepartmentCode,
    U.CertificateCode,
    U.IsActive,
    R.Name AS RoleName,
    U.CreatedAt,
    U.CreatedBy,
    U.CreationSource,
    U.UpdatedAt,
    U.UpdatedBy
{sqlBase}
ORDER BY {sortColumn} {sortDirection}
OFFSET @Start ROWS FETCH NEXT @Length ROWS ONLY";

            parameters.Add("Start", start);
            parameters.Add("Length", length);

            var users = await conn.QueryAsync<dynamic>(sqlQuery, parameters);

            var dataList = new List<object>();

            var allRoles = (await _examService.GetAllRolesAsync()).ToList();
            var allShifts = (await _examService.GetAllShiftsAsync()).ToList();
            var allDepartments = (await _examService.GetAllDepartmentsAsync()).ToList();

            var currentLoggedInUser = await _userManager.GetUserAsync(User);
            var loggedInUserRoles = currentLoggedInUser != null ? (await _userManager.GetRolesAsync(currentLoggedInUser)).ToList() : new List<string>();

            bool canEditProfile = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "UpdateUserProfile"));
            bool canEditShift = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "UpdateUserShift"));
            bool canEditDepartment = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "UpdateUserDepartment"));
            bool canChangeRole = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "UpdateUserRole"));
            bool canResetPassword = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "ResetUserPassword"));
            bool canSendMessage = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "SendCustomEmail"));
            bool canDeleteUser = isAdmin || (currentLoggedInUser != null && (await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "DeleteUser") || await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "DeleteUserPermanently")));
            bool canToggleStatus = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(loggedInUserRoles, "Admin", "DeactivateUser"));

            foreach (var u in users)
            {
                string userId = u.Id;
                string email = u.Email ?? "";
                string fullNameVal = u.FullName ?? "";
                string userName = !string.IsNullOrWhiteSpace(fullNameVal) ? fullNameVal : (u.UserName ?? "");
                string userCode = u.Code ?? "";
                string branchNameVal = u.BranchName ?? "GLOBAL";
                string roleName = u.RoleName ?? "User";
                string shiftName = u.ShiftName ?? "";
                bool isActive = u.IsActive ?? true;
                string certCode = u.CertificateCode ?? "";
                string branchId = u.BranchId?.ToString() ?? "";
                string shiftId = u.ShiftId?.ToString() ?? "0";

                // Generate HTML for Personnel Column
                string avatarChar = string.IsNullOrEmpty(userName) ? "?" : userName.Trim().Substring(0, 1).ToUpper();
                string displayUserName = userName.Replace("_", " ");
                string subCode = string.IsNullOrWhiteSpace(userCode) 
                    ? ("SYS-" + userId.Substring(0, Math.Min(8, userId.Length)).ToUpper()) 
                    : userCode;

                string personnelHtml = $@"
                    <div class='flex items-center gap-2.5'>
                        <div class='js-user-avatar w-8 h-8 bg-slate-100 dark:bg-slate-800 rounded-lg flex items-center justify-center font-bold text-xs text-slate-400 shrink-0'>{avatarChar}</div>
                        <div class='flex flex-col min-w-0'>
                            <span class='js-user-display font-bold text-xs text-slate-900 dark:text-white truncate max-w-[150px]'>{displayUserName}</span>
                            <span class='js-user-sub text-[9px] font-bold text-slate-400 uppercase'>{subCode}</span>
                        </div>
                    </div>";

                // Email Column
                string emailHtml = $"<span class='js-user-email text-xs font-medium text-slate-500 truncate max-w-[160px] inline-block' title='{email}'>{email}</span>";

                // Branch Column
                string branchHtml = $@"
                    <div class='flex items-center gap-1'>
                        <span class='js-user-branch-name text-[9px] font-bold text-brand-600 dark:text-brand-400 uppercase tracking-wider bg-brand-50 dark:bg-brand-500/10 px-2 py-0.5 rounded'>{branchNameVal}</span>
                    </div>";

                // Status Column (Active / Inactive)
                string statusHtml = isActive
                    ? "<span class='inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-[10px] font-black uppercase tracking-wider bg-emerald-50 text-emerald-700 dark:bg-emerald-950/40 dark:text-emerald-400 border border-emerald-200/80 dark:border-emerald-800/60 shadow-2xs whitespace-nowrap'><span class='w-1.5 h-1.5 rounded-full bg-emerald-500'></span> Active</span>"
                    : "<span class='inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-[10px] font-black uppercase tracking-wider bg-rose-50 text-rose-600 dark:bg-rose-950/40 dark:text-rose-400 border border-rose-200/80 dark:border-rose-800/60 shadow-2xs whitespace-nowrap'><span class='w-1.5 h-1.5 rounded-full bg-rose-500'></span> Inactive</span>";

                // Security Code Column
                string codeHtml = $"<span class='js-user-code font-mono font-bold text-slate-400 bg-slate-50 dark:bg-slate-800 px-2 py-0.5 rounded text-xs'>{userCode}</span>";

                // Role Options
                string roleSelectOptions = "";
                string selectedRoleDisplay = roleName.ToUpper();
                foreach (var r in allRoles)
                {
                    bool isSel = string.Equals(r.RoleName, roleName, StringComparison.OrdinalIgnoreCase);
                    string sel = isSel ? "selected" : "";
                    if (isSel) selectedRoleDisplay = r.RoleName.ToUpper();
                    roleSelectOptions += $"<option value='{r.RoleId}' {sel}>{r.RoleName.ToUpper()}</option>";
                }

                // Classification Column (Self-contained Role Selector if permitted, or Badge)
                string roleHtml = "";
                if (canChangeRole)
                {
                    roleHtml = $@"
                        <form action='/Admin/UpdateUserRole' method='post' class='ajax-update-form m-0 p-0 inline-block' data-type='role'>
                            <input type='hidden' name='userId' value='{userId}' />
                            <button type='button' class='custom-select-trigger group flex items-center justify-between gap-1.5 px-2.5 py-1 rounded-lg border border-slate-200/90 dark:border-slate-700/80 bg-slate-100/90 hover:bg-slate-200/90 dark:bg-slate-800 dark:hover:bg-slate-700/90 text-slate-800 dark:text-slate-200 text-[10px] font-extrabold uppercase tracking-wider shadow-2xs transition-all cursor-pointer select-none max-w-[130px] truncate' title='Change Classification / تعديل الوظيفة'>
                                <span class='trigger-label truncate'>{selectedRoleDisplay}</span>
                                <i class='fas fa-chevron-down text-[8px] text-slate-400 group-hover:text-slate-600 dark:group-hover:text-slate-300 transition-transform shrink-0'></i>
                            </button>
                            <select name='roleId' onchange=""$(this).closest('form').submit();"" class='hidden'>
                                {roleSelectOptions}
                            </select>
                        </form>";
                }
                else
                {
                    roleHtml = $"<span class='text-[9px] font-bold text-white bg-slate-900 dark:bg-brand-500/20 dark:text-brand-400 px-2 py-0.5 rounded-full uppercase tracking-wider'>{roleName.ToUpper()}</span>";
                }

                // Shift Options
                string shiftSelectOptions = "<option value='0'>-- NO SHIFT --</option>";
                string selectedShiftDisplay = "-- NO SHIFT --";
                foreach (var s in allShifts)
                {
                    bool isSel = string.Equals(shiftName, s.ShiftName, StringComparison.OrdinalIgnoreCase);
                    string sel = isSel ? "selected" : "";
                    string startTimeStr = DateTime.Today.Add(s.StartTime).ToString("hh:mm tt");
                    string endTimeStr = DateTime.Today.Add(s.EndTime).ToString("hh:mm tt");
                    string durationStr = s.DurationHours > 0 ? $" • {s.DurationHours}h" : "";
                    string fullLabel = $"{s.ShiftName.ToUpper()} ({startTimeStr} - {endTimeStr}{durationStr})";
                    if (isSel) selectedShiftDisplay = fullLabel;
                    shiftSelectOptions += $"<option value='{s.Id}' data-name='{s.ShiftName.ToUpper()}' data-time='{startTimeStr} — {endTimeStr}' {sel}>{fullLabel}</option>";
                }

                // Shift Column (Self-contained Shift Selector if permitted, or Shift Info)
                string shiftHtml = "";
                if (canEditShift)
                {
                    shiftHtml = $@"
                        <form action='/Admin/UpdateUserShift' method='post' class='ajax-update-form m-0 p-0 inline-block' data-type='shift'>
                            <input type='hidden' name='userId' value='{userId}' />
                            <button type='button' class='custom-select-trigger group flex items-center justify-between gap-1.5 px-2.5 py-1 rounded-lg border border-amber-200/80 dark:border-amber-800/60 bg-amber-50/70 hover:bg-amber-100/80 dark:bg-amber-950/30 dark:hover:bg-amber-900/50 text-amber-900 dark:text-amber-300 text-[9.5px] font-bold shadow-2xs transition-all cursor-pointer select-none max-w-[140px] truncate' title='Change Shift / تعديل الشيفت'>
                                <span class='trigger-label truncate'>{selectedShiftDisplay}</span>
                                <i class='fas fa-chevron-down text-[8px] text-amber-400 group-hover:text-amber-600 dark:group-hover:text-amber-300 transition-transform shrink-0'></i>
                            </button>
                            <select name='newShiftId' onchange=""$(this).closest('form').submit();"" class='hidden'>
                                {shiftSelectOptions}
                            </select>
                        </form>";
                }
                else if (!string.IsNullOrWhiteSpace(shiftName))
                {
                    string startTimeStr = u.StartTime is TimeSpan st ? DateTime.Today.Add(st).ToString("hh:mm tt") : "";
                    string endTimeStr = u.EndTime is TimeSpan et ? DateTime.Today.Add(et).ToString("hh:mm tt") : "";
                    shiftHtml = $@"
                        <div class='flex flex-col'>
                            <span class='text-[9px] font-bold italic uppercase'>{shiftName}</span>
                            <span class='text-[8px] font-bold text-slate-400'>{startTimeStr} — {endTimeStr}</span>
                        </div>";
                }
                else
                {
                    shiftHtml = "<span class='text-[9px] font-bold text-rose-500/50 uppercase'>Unassigned</span>";
                }

                int? deptId = u.DepartmentId != null ? (int?)u.DepartmentId : null;
                string deptName = (string?)u.DepartmentName ?? "";
                string deptCode = (string?)u.DepartmentCode ?? "";

                // Department Options
                string deptSelectOptions = "<option value='0'>-- NO DEPARTMENT --</option>";
                string selectedDeptDisplay = "-- NO DEPARTMENT --";
                foreach (var d in allDepartments)
                {
                    bool isSel = (deptId.HasValue && deptId.Value == d.Id);
                    string sel = isSel ? "selected" : "";
                    string label = $"{d.Name} ({d.Code})";
                    if (isSel) selectedDeptDisplay = label;
                    deptSelectOptions += $"<option value='{d.Id}' {sel}>{label}</option>";
                }

                // Department Column (Interactive AJAX Dropdown if permitted, or Badge)
                string departmentHtml = "";
                if (canEditDepartment)
                {
                    departmentHtml = $@"
                        <form action='/Admin/UpdateUserDepartment' method='post' class='ajax-update-form m-0 p-0 inline-block' data-type='department'>
                            <input type='hidden' name='userId' value='{userId}' />
                            <button type='button' class='custom-select-trigger group flex items-center justify-between gap-1.5 px-2.5 py-1 rounded-lg border border-sky-200/80 dark:border-sky-800/60 bg-sky-50/70 hover:bg-sky-100/80 dark:bg-sky-950/30 dark:hover:bg-sky-900/50 text-sky-900 dark:text-sky-300 text-[9.5px] font-bold shadow-2xs transition-all cursor-pointer select-none max-w-[140px] truncate' title='Change Department / تعديل القسم'>
                                <span class='trigger-label truncate'>{selectedDeptDisplay}</span>
                                <i class='fas fa-chevron-down text-[8px] text-sky-400 group-hover:text-sky-600 dark:group-hover:text-sky-300 transition-transform shrink-0'></i>
                            </button>
                            <select name='departmentId' onchange=""$(this).closest('form').submit();"" class='hidden' title='Department / القسم'>
                                {deptSelectOptions}
                            </select>
                        </form>";
                }
                else if (!string.IsNullOrWhiteSpace(deptName))
                {
                    departmentHtml = $"<span class='px-2 py-0.5 rounded-full text-[9px] font-bold bg-sky-50 text-sky-700 dark:bg-sky-950/40 dark:text-sky-300 border border-sky-200/60 dark:border-sky-800/60 uppercase tracking-wider inline-flex items-center gap-1'><i class='fas fa-tags text-[7px]'></i> {deptName}</span>";
                }
                else
                {
                    departmentHtml = "<span class='text-[9px] font-semibold text-slate-400 italic'>Unassigned</span>";
                }

                // Audit / Activity Column (Combined Creation Source & Creator + Last Modified in a sleek, compact layout - visible to Admin only)
                string auditHtml = "";
                if (isAdmin)
                {
                    DateTime? cd = u.CreatedAt != null ? (DateTime?)u.CreatedAt : null;
                    DateTime? ud = u.UpdatedAt != null ? (DateTime?)u.UpdatedAt : null;
                    string? cSource = (string?)u.CreationSource;
                    string cByStr = string.IsNullOrWhiteSpace((string?)u.CreatedBy) ? "System" : (string)u.CreatedBy;
                    string uByStr = string.IsNullOrWhiteSpace((string?)u.UpdatedBy) ? "System" : (string)u.UpdatedBy;

                    string createdPart = "";
                    if (cd.HasValue || !string.IsNullOrWhiteSpace(cSource) || !string.IsNullOrWhiteSpace((string?)u.CreatedBy))
                    {
                        string cDateStr = cd.HasValue ? cd.Value.ToString("dd/MM/yy HH:mm") : "";
                        string cDateFull = cd.HasValue ? cd.Value.ToString("yyyy-MM-dd HH:mm") : "Initial Registry";

                        string badgeLabel;
                        string badgeColor;
                        string iconClass;
                        string tooltipSource;

                        if (!string.IsNullOrEmpty(cSource) && cSource.Contains("New Come", StringComparison.OrdinalIgnoreCase))
                        {
                            badgeLabel = "NEW COME";
                            badgeColor = "bg-emerald-50 text-emerald-700 dark:bg-emerald-950/40 dark:text-emerald-400 border-emerald-200/60";
                            iconClass = "fa-user-check";
                            tooltipSource = "Accept New Come (قبول طلب انضمام)";
                        }
                        else if (!string.IsNullOrEmpty(cSource) && cSource.Contains("Manual", StringComparison.OrdinalIgnoreCase))
                        {
                            badgeLabel = "MANUAL";
                            badgeColor = "bg-purple-50 text-purple-700 dark:bg-purple-950/40 dark:text-purple-400 border-purple-200/60";
                            iconClass = "fa-user-plus";
                            tooltipSource = "Manual Registration (إضافة يدوية)";
                        }
                        else // Upload File (.xlsx)
                        {
                            badgeLabel = "UPLOAD";
                            badgeColor = "bg-sky-50 text-sky-700 dark:bg-sky-950/40 dark:text-sky-400 border-sky-200/60";
                            iconClass = "fa-file-excel";
                            tooltipSource = "File Upload (.xlsx) (رفع ملف إكسيل)";
                        }

                        string fullTitle = $"Created via: {tooltipSource}&#10;Date: {cDateFull}&#10;By: @{cByStr}";
                        string dateText = !string.IsNullOrEmpty(cDateStr)
                            ? $"<span class='text-[9px] font-bold text-slate-700 dark:text-slate-300'>{cDateStr}</span>"
                            : "<span class='text-[8px] font-semibold text-slate-400 italic'>Batch File</span>";

                        createdPart = $@"
                            <div class='flex flex-col gap-0.5' title='{fullTitle}'>
                                <div class='flex items-center gap-1.5 whitespace-nowrap'>
                                    <span class='px-1.5 py-0.5 rounded text-[8px] font-black border uppercase {badgeColor} inline-flex items-center gap-0.5 shrink-0'>
                                        <i class='fas {iconClass} text-[7px]'></i> {badgeLabel}
                                    </span>
                                    {dateText}
                                </div>
                                <div class='text-[8px] font-semibold text-slate-500 dark:text-slate-400 uppercase break-words leading-tight pl-0.5'>@{cByStr}</div>
                            </div>";
                    }

                    string updatedPart = "";
                    if (ud.HasValue)
                    {
                        string uDateStr = ud.Value.ToString("dd/MM/yy HH:mm");
                        string uDateFull = ud.Value.ToString("yyyy-MM-dd HH:mm");
                        string editTitle = $"Last Modified (آخر تعديل):&#10;Date: {uDateFull}&#10;By: @{uByStr}";
                        updatedPart = $@"
                            <div class='flex flex-col gap-0.5' title='{editTitle}'>
                                <div class='flex items-center gap-1.5 whitespace-nowrap'>
                                    <span class='px-1.5 py-0.5 rounded text-[8px] font-black bg-amber-50 text-amber-700 dark:bg-amber-950/40 dark:text-amber-400 border border-amber-200/60 uppercase inline-flex items-center gap-0.5 shrink-0'>
                                        <i class='fas fa-pen text-[7px]'></i> EDIT
                                    </span>
                                    <span class='text-[9px] font-bold text-slate-700 dark:text-slate-300'>{uDateStr}</span>
                                </div>
                                <div class='text-[8px] font-bold text-brand-600 dark:text-brand-400 uppercase break-words leading-tight pl-0.5'>@{uByStr}</div>
                            </div>";
                    }

                    if (!string.IsNullOrEmpty(createdPart) || !string.IsNullOrEmpty(updatedPart))
                    {
                        auditHtml = $@"<div class='flex flex-col gap-1.5 py-0.5 min-w-[130px] max-w-[200px]'>{createdPart}{updatedPart}</div>";
                    }
                    else
                    {
                        auditHtml = "<span class='text-slate-300 dark:text-slate-600 text-xs font-bold'>—</span>";
                    }
                }

                // Actions Column (Ultra-compact 2-row layout with guaranteed fit, no horizontal scroll)
                string statusButton = "";
                if (canToggleStatus)
                {
                    if (isActive)
                    {
                        statusButton = $@"
                            <button type='button' onclick=""deactivateUser('{userId}')"" class='flex-1 bg-rose-50 hover:bg-rose-500 hover:text-white text-rose-600 dark:bg-rose-950/30 dark:text-rose-400 py-1 px-2 rounded-lg transition-all border border-rose-100 dark:border-rose-900/50 flex items-center justify-center gap-1 text-[9px] font-bold uppercase shadow-xs whitespace-nowrap' title='Deactivate Personnel'>
                                <i class='fas fa-ban text-[8px]'></i> Deactivate
                            </button>";
                    }
                    else
                    {
                        statusButton = $@"
                            <button type='button' onclick=""activateUser('{userId}')"" class='flex-1 bg-emerald-50 hover:bg-emerald-500 hover:text-white text-emerald-600 dark:bg-emerald-950/30 dark:text-emerald-400 py-1 px-2 rounded-lg transition-all border border-emerald-100 dark:border-emerald-900/50 flex items-center justify-center gap-1 text-[9px] font-bold uppercase shadow-xs whitespace-nowrap' title='Activate Personnel'>
                                <i class='fas fa-check-circle text-[8px]'></i> Activate
                            </button>";
                    }
                }

                var userNameEscaped = userName.Replace("'", "\\'");

                string editBtn = (canEditProfile || canEditShift) ? $@"
                    <button type='button' class='js-edit-personnel px-2 py-1 rounded-lg bg-slate-100 hover:bg-brand-50 hover:text-brand-600 dark:bg-slate-800 dark:hover:bg-slate-700 text-slate-700 dark:text-slate-200 border border-slate-200 dark:border-slate-700 text-[9px] font-extrabold uppercase transition-all flex items-center gap-1 shadow-xs' title='Edit Personnel'>
                        <i class='fas fa-pen text-[8px]'></i> Edit
                    </button>" : "";

                string deleteBtn = canDeleteUser ? $@"
                    <button type='button' onclick=""deleteUser('{userId}')"" class='w-6 h-6 rounded-lg bg-slate-50 hover:bg-rose-500 hover:text-white dark:bg-slate-900 text-slate-400 hover:border-rose-500 border border-slate-200 dark:border-slate-700 text-[9px] transition-all flex items-center justify-center shadow-xs' title='Delete Personnel'>
                        <i class='fas fa-trash-alt text-[9px]'></i>
                    </button>" : "";

                string sendMsgBtn = canSendMessage ? $@"
                    <button type='button' onclick=""openSendMailModal('{userId}', '{userNameEscaped}')"" class='w-6 h-6 rounded-lg bg-sky-50 hover:bg-sky-500 hover:text-white dark:bg-sky-950/30 text-sky-600 dark:text-sky-400 border border-sky-100 dark:border-sky-900/40 text-[9px] transition-all flex items-center justify-center shadow-xs' title='Send Custom Message'>
                        <i class='fas fa-paper-plane text-[8px]'></i>
                    </button>" : "";

                string passwordGroup = canResetPassword ? $@"
                    <div class='inline-flex rounded-lg shadow-xs border border-amber-200 dark:border-amber-800/80 overflow-hidden bg-amber-50 dark:bg-amber-950/30'>
                        <button type='button' onclick=""resetPassword('{userId}')"" class='px-1.5 py-1 text-amber-700 hover:bg-amber-500 hover:text-white dark:text-amber-400 text-[9px] font-extrabold uppercase transition-all flex items-center gap-0.5' title='Reset Password'>
                            <i class='fas fa-key text-[8px]'></i> Pass
                        </button>
                        <button type='button' onclick=""viewSavedPassword('{userId}', '{userNameEscaped}')"" class='px-1.5 py-1 border-l border-amber-200 dark:border-amber-800/80 text-amber-700 hover:bg-amber-500 hover:text-white dark:text-amber-400 text-[9px] transition-all flex items-center justify-center' title='Show Saved Password'>
                            <i class='fas fa-eye text-[9px]'></i>
                        </button>
                    </div>" : "";

                string topRowActions = (string.IsNullOrEmpty(editBtn) && string.IsNullOrEmpty(sendMsgBtn) && string.IsNullOrEmpty(deleteBtn))
                    ? ""
                    : $@"<div class='flex items-center justify-end gap-1'>{editBtn}{sendMsgBtn}{deleteBtn}</div>";

                string bottomRowActions = (string.IsNullOrEmpty(statusButton) && string.IsNullOrEmpty(passwordGroup))
                    ? ""
                    : $@"<div class='flex items-center justify-end gap-1'>{statusButton}{passwordGroup}</div>";

                string actionsHtml = $@"
                    <div class='flex flex-col gap-1 py-0.5 w-[165px] ml-auto'>
                        {topRowActions}
                        {bottomRowActions}
                    </div>";

                dataList.Add(new {
                    personnel = personnelHtml,
                    email = emailHtml,
                    branch = branchHtml,
                    status = statusHtml,
                    code = codeHtml,
                    classification = roleHtml,
                    shift = shiftHtml,
                    department = departmentHtml,
                    audit = auditHtml,
                    actions = actionsHtml,
                    DT_RowId = userId,
                    DT_RowAttr = new { 
                        data_user_id = userId,
                        data_email = email,
                        data_username = userName,
                        data_usercode = userCode,
                        data_branch_id = branchId,
                        data_shift_id = shiftId,
                        data_department_id = deptId?.ToString() ?? ""
                    }
                });
            }

            return Json(new {
                draw = draw,
                recordsTotal = totalRecords,
                recordsFiltered = filteredRecords,
                data = dataList
            });
        }

        [HttpGet]
        public async Task<IActionResult> ExportFilteredUsersToExcel(string? search, string? classification, string? branchName, string? department, string? shift, string? shiftGroup, string? status = null)
        {
            using var conn = new SqlConnection(_connectionString);
            var currentUser = await _userManager.GetUserAsync(User);
            var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);

            string sqlBase = @"
FROM dbo.AspNetUsers U WITH(NOLOCK)
OUTER APPLY (
    SELECT TOP 1 R2.Id, R2.Name
    FROM dbo.AspNetUserRoles UR2 WITH(NOLOCK)
    INNER JOIN dbo.AspNetRoles R2 WITH(NOLOCK) ON UR2.RoleId = R2.Id
    WHERE UR2.UserId = U.Id
    ORDER BY CASE WHEN R2.Name IN ('Pharmacist', 'Assistant') THEN 0 ELSE 1 END, R2.Name DESC
) R
LEFT JOIN dbo.Shifts S WITH(NOLOCK) ON S.Id = U.ShiftId
LEFT JOIN dbo.Branches B WITH(NOLOCK) ON U.BranchId = B.Id
LEFT JOIN dbo.Departments D WITH(NOLOCK) ON U.DepartmentId = D.Id
WHERE 1 = 1";

            var parameters = new DynamicParameters();

            if (allowedBranches != null)
            {
                if (!allowedBranches.Any())
                {
                    sqlBase += " AND 1 = 0";
                }
                else
                {
                    sqlBase += " AND UPPER(B.BranchName) IN @AllowedBranches";
                    parameters.Add("AllowedBranches", allowedBranches.Select(b => b.ToUpper()).ToList());
                }
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                sqlBase += " AND (U.UserName LIKE @Search OR U.Email LIKE @Search OR U.UserCode LIKE @Search)";
                parameters.Add("Search", $"%{search.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(classification))
            {
                var classList = classification.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                               .Select(c => c.Trim().ToUpper())
                                               .Where(c => c != "ALL")
                                               .ToList();
                if (classList.Any())
                {
                    sqlBase += " AND EXISTS (SELECT 1 FROM dbo.AspNetUserRoles UR3 WITH(NOLOCK) INNER JOIN dbo.AspNetRoles R3 WITH(NOLOCK) ON UR3.RoleId = R3.Id WHERE UR3.UserId = U.Id AND UPPER(R3.Name) IN @Classifications)";
                    parameters.Add("Classifications", classList);
                }
            }

            if (!string.IsNullOrWhiteSpace(branchName))
            {
                var branchList = branchName.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                           .Select(b => b.Trim().ToUpper())
                                           .Where(b => b != "ALL")
                                           .ToList();

                if (branchList.Any())
                {
                    bool hasGlobal = branchList.Contains("GLOBAL");
                    var nonGlobal = branchList.Where(b => b != "GLOBAL").ToList();

                    if (hasGlobal && nonGlobal.Any())
                    {
                        sqlBase += " AND (B.BranchName IS NULL OR UPPER(B.BranchName) IN @BranchList)";
                        parameters.Add("BranchList", nonGlobal);
                    }
                    else if (hasGlobal)
                    {
                        sqlBase += " AND B.BranchName IS NULL";
                    }
                    else
                    {
                        sqlBase += " AND UPPER(B.BranchName) IN @BranchList";
                        parameters.Add("BranchList", branchList);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(department))
            {
                var deptList = department.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                         .Select(d => d.Trim().ToUpper())
                                         .Where(d => d != "ALL")
                                         .ToList();
                if (deptList.Any())
                {
                    bool hasUnassigned = deptList.Contains("UNASSIGNED") || deptList.Contains("NONE") || deptList.Contains("بدون قسم");
                    var namedDepts = deptList.Where(d => d != "UNASSIGNED" && d != "NONE" && d != "بدون قسم").ToList();

                    if (hasUnassigned && namedDepts.Any())
                    {
                        sqlBase += " AND (U.DepartmentId IS NULL OR UPPER(D.Name) IN @DeptList OR UPPER(D.Code) IN @DeptList)";
                        parameters.Add("DeptList", namedDepts);
                    }
                    else if (hasUnassigned)
                    {
                        sqlBase += " AND U.DepartmentId IS NULL";
                    }
                    else
                    {
                        sqlBase += " AND (UPPER(D.Name) IN @DeptList OR UPPER(D.Code) IN @DeptList)";
                        parameters.Add("DeptList", namedDepts);
                    }
                }
            }

            if (!string.IsNullOrEmpty(shiftGroup))
            {
                var groupList = shiftGroup.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                          .Select(g => g.Trim())
                                          .Where(g => !string.Equals(g, "ALL", StringComparison.OrdinalIgnoreCase))
                                          .ToList();
                if (groupList.Any())
                {
                    bool hasUnassignedGroup = groupList.Any(g => g.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) || g.Equals("NONE", StringComparison.OrdinalIgnoreCase) || g.Contains("بدون"));
                    var namedOrIdGroups = groupList.Where(g => !g.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) && !g.Equals("NONE", StringComparison.OrdinalIgnoreCase) && !g.Contains("بدون")).ToList();

                    var groupIds = namedOrIdGroups.Where(g => int.TryParse(g, out _)).Select(int.Parse).ToList();
                    var groupNames = namedOrIdGroups.Where(g => !int.TryParse(g, out _)).Select(g => g.ToUpper()).ToList();

                    var groupConditions = new List<string>();
                    if (groupIds.Any() || groupNames.Any())
                    {
                        var conds = new List<string>();
                        if (groupIds.Any()) conds.Add("sg.Id IN @ShiftGroupIds");
                        if (groupNames.Any()) conds.Add("UPPER(sg.GroupName) IN @ShiftGroupNames");

                        groupConditions.Add($@"EXISTS (
                            SELECT 1 FROM dbo.ShiftGroupItems sgi WITH (NOLOCK)
                            JOIN dbo.ShiftGroups sg WITH (NOLOCK) ON sgi.GroupId = sg.Id
                            WHERE sgi.ShiftId = U.ShiftId AND ({string.Join(" OR ", conds)})
                        )");
                        if (groupIds.Any()) parameters.Add("ShiftGroupIds", groupIds);
                        if (groupNames.Any()) parameters.Add("ShiftGroupNames", groupNames);
                    }

                    if (hasUnassignedGroup)
                    {
                        groupConditions.Add("(U.ShiftId IS NULL OR NOT EXISTS (SELECT 1 FROM dbo.ShiftGroupItems sgi WITH (NOLOCK) WHERE sgi.ShiftId = U.ShiftId))");
                    }

                    if (groupConditions.Any())
                    {
                        sqlBase += $" AND ({string.Join(" OR ", groupConditions)})";
                    }
                }
            }

            if (!string.IsNullOrEmpty(shift))
            {
                var shiftList = shift.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                     .Select(s => s.Trim())
                                     .Where(s => !string.Equals(s, "ALL", StringComparison.OrdinalIgnoreCase))
                                     .ToList();
                if (shiftList.Any())
                {
                    bool hasUnassignedShift = shiftList.Any(s => s.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) || s.Equals("NONE", StringComparison.OrdinalIgnoreCase) || s.Equals("0") || s.Contains("بدون"));
                    var namedOrIdShifts = shiftList.Where(s => !s.Equals("UNASSIGNED", StringComparison.OrdinalIgnoreCase) && !s.Equals("NONE", StringComparison.OrdinalIgnoreCase) && !s.Equals("0") && !s.Contains("بدون")).ToList();

                    var shiftIds = namedOrIdShifts.Where(s => int.TryParse(s, out _)).Select(int.Parse).ToList();
                    var shiftNames = namedOrIdShifts.Where(s => !int.TryParse(s, out _)).Select(s => s.ToUpper()).ToList();

                    var shiftConditions = new List<string>();
                    if (shiftIds.Any() || shiftNames.Any())
                    {
                        var conds = new List<string>();
                        if (shiftIds.Any()) conds.Add("U.ShiftId IN @ShiftIds");
                        if (shiftNames.Any()) conds.Add("UPPER(S.ShiftName) IN @ShiftNames");
                        shiftConditions.Add($"({string.Join(" OR ", conds)})");

                        if (shiftIds.Any()) parameters.Add("ShiftIds", shiftIds);
                        if (shiftNames.Any()) parameters.Add("ShiftNames", shiftNames);
                    }

                    if (hasUnassignedShift)
                    {
                        shiftConditions.Add("(U.ShiftId IS NULL OR U.ShiftId = 0)");
                    }

                    if (shiftConditions.Any())
                    {
                        sqlBase += $" AND ({string.Join(" OR ", shiftConditions)})";
                    }
                }
            }

            if (!string.IsNullOrEmpty(status))
            {
                var statusList = status.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                       .Select(s => s.Trim().ToUpperInvariant())
                                       .Where(s => s != "ALL")
                                       .Distinct()
                                       .ToList();
                bool wantActive = statusList.Contains("ACTIVE") || statusList.Contains("1") || statusList.Contains("TRUE");
                bool wantInactive = statusList.Contains("INACTIVE") || statusList.Contains("0") || statusList.Contains("FALSE");

                if (wantActive && !wantInactive)
                {
                    sqlBase += " AND ISNULL(U.IsActive, 1) = 1";
                }
                else if (wantInactive && !wantActive)
                {
                    sqlBase += " AND ISNULL(U.IsActive, 1) = 0";
                }
            }

            string sqlQuery = $@"
SELECT
    U.UserName,
    U.FullName,
    U.Email,
    U.PhoneNumber AS Phone,
    U.UserCode AS Code,
    B.BranchName,
    ISNULL(U.IsActive, 1) AS IsActive,
    S.ShiftName,
    D.Name AS DepartmentName,
    D.Code AS DepartmentCode,
    R.Name AS RoleName,
    U.CreatedAt,
    U.CreatedBy,
    U.CreationSource,
    U.UpdatedAt,
    U.UpdatedBy
{sqlBase}
ORDER BY U.UserName ASC";

            var users = (await conn.QueryAsync<dynamic>(sqlQuery, parameters)).ToList();

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Filtered Personnel");

            worksheet.Cell(1, 1).Value = "User Name";
            worksheet.Cell(1, 2).Value = "Full Name";
            worksheet.Cell(1, 3).Value = "E-Mail";
            worksheet.Cell(1, 4).Value = "Phone";
            worksheet.Cell(1, 5).Value = "Branch";
            worksheet.Cell(1, 6).Value = "Status";
            worksheet.Cell(1, 7).Value = "Security Code";
            worksheet.Cell(1, 8).Value = "Classification";
            worksheet.Cell(1, 9).Value = "Shift";
            worksheet.Cell(1, 10).Value = "Department";
            worksheet.Cell(1, 11).Value = "Created At";
            worksheet.Cell(1, 12).Value = "Created By";
            worksheet.Cell(1, 13).Value = "Creation Method";
            worksheet.Cell(1, 14).Value = "Last Modified At";
            worksheet.Cell(1, 15).Value = "Last Modified By";

            var headerRange = worksheet.Range("A1:O1");
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Font.FontColor = XLColor.White;
            headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a");
            headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            int rowIdx = 2;
            foreach (var u in users)
            {
                bool isAct = u.IsActive == null || Convert.ToBoolean(u.IsActive);
                worksheet.Cell(rowIdx, 1).Value = u.UserName ?? "";
                worksheet.Cell(rowIdx, 2).Value = u.FullName ?? "";
                worksheet.Cell(rowIdx, 3).Value = u.Email ?? "";
                worksheet.Cell(rowIdx, 4).Value = u.Phone ?? "";
                worksheet.Cell(rowIdx, 5).Value = u.BranchName ?? "GLOBAL";
                worksheet.Cell(rowIdx, 6).Value = isAct ? "Active" : "Inactive";
                worksheet.Cell(rowIdx, 7).Value = u.Code ?? "";
                worksheet.Cell(rowIdx, 8).Value = (u.RoleName ?? "Trainee").ToString().ToUpper();
                worksheet.Cell(rowIdx, 9).Value = u.ShiftName ?? "Unassigned";
                worksheet.Cell(rowIdx, 10).Value = u.DepartmentName ?? "Unassigned";

                DateTime? ca = u.CreatedAt != null ? (DateTime?)u.CreatedAt : null;
                DateTime? ua = u.UpdatedAt != null ? (DateTime?)u.UpdatedAt : null;
                worksheet.Cell(rowIdx, 11).Value = ca.HasValue ? ca.Value.ToString("yyyy-MM-dd HH:mm:ss") : "";
                worksheet.Cell(rowIdx, 12).Value = (string?)u.CreatedBy ?? "";
                worksheet.Cell(rowIdx, 13).Value = (string?)u.CreationSource ?? "Upload File";
                worksheet.Cell(rowIdx, 14).Value = ua.HasValue ? ua.Value.ToString("yyyy-MM-dd HH:mm:ss") : "";
                worksheet.Cell(rowIdx, 15).Value = (string?)u.UpdatedBy ?? "";
                rowIdx++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            string fileName = $"Personnel_Filtered_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
            return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddUser(RegisterDTO dto, string? adminPassword, List<int>? weeklyExamIds = null)
        {
            if (!ModelState.IsValid)
            {
                var errors = string.Join(", ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
                return Json(new { success = false, message = "بيانات غير مكتملة أو غير صالحة: " + errors });
            }

            if (string.Equals(dto.RoleName?.Trim(), "Admin", StringComparison.OrdinalIgnoreCase) && adminPassword != "123456")
            {
                return Json(new { success = false, message = "كلمة المرور غير صحيحة! لا يمكن إنشاء حساب بصلاحية Admin بدون الرقم السري الصحيح." });
            }

            // 1. Restriction: Branch is required and must exist
            if (!dto.BranchId.HasValue || dto.BranchId.Value <= 0)
            {
                return Json(new { success = false, message = "الفرع إلزامي! لا يمكن إضافة موظف بدون تحديد فرع." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var branchExists = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM Branches WHERE Id = @BranchId", new { BranchId = dto.BranchId.Value });
            if (branchExists == 0)
            {
                return Json(new { success = false, message = "الفرع المحدد غير موجود في قاعدة البيانات." });
            }

            // 2. Restriction: UserCode is required and must not already exist
            if (string.IsNullOrWhiteSpace(dto.UserCode))
            {
                return Json(new { success = false, message = "كود الموظف إلزامي!" });
            }

            string cleanCode = dto.UserCode.Trim();
            if (double.TryParse(cleanCode, out var ucNum))
            {
                cleanCode = ((long)ucNum).ToString();
            }

            var existingByCode = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT TOP 1 Id, UserName, FullName, Email, UserCode 
                FROM AspNetUsers 
                WHERE LTRIM(RTRIM(UserCode)) = @Code 
                   OR (TRY_CAST(UserCode AS BIGINT) IS NOT NULL 
                       AND TRY_CAST(@Code AS BIGINT) IS NOT NULL 
                       AND TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT))",
                new { Code = cleanCode });

            if (existingByCode != null)
            {
                string existingName = existingByCode.FullName ?? existingByCode.UserName ?? "";
                return Json(new { success = false, message = $"كود الموظف '{dto.UserCode}' موجود مسبقاً في النظام ومسجل باسم ({existingName}). لا يمكن تكرار الكود." });
            }

            // 3. Restriction: Email must not already exist
            var existingByEmail = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT TOP 1 Id, UserName, FullName, Email 
                FROM AspNetUsers 
                WHERE LOWER(LTRIM(RTRIM(Email))) = LOWER(@Email)",
                new { Email = dto.Email.Trim() });

            if (existingByEmail != null)
            {
                string existingName = existingByEmail.FullName ?? existingByEmail.UserName ?? "";
                return Json(new { success = false, message = $"البريد الإلكتروني '{dto.Email}' مسجل مسبقاً لمستخدم آخر ({existingName})." });
            }

            string adminName = User.Identity?.Name ?? "Admin";
            var user = new ApplicationUser
            {
                UserName = dto.UserName,
                FullName = dto.UserName,
                Email = dto.Email,
                PhoneNumber = dto.Phone,
                BranchId = dto.BranchId,
                UserCode = cleanCode,
                ShiftId = dto.ShiftId,
                DepartmentId = (dto.DepartmentId.HasValue && dto.DepartmentId.Value > 0) ? dto.DepartmentId : null,
                CertificateCode = dto.CertificateCode,
                IsActive = true,
                CreatedAt = DateTime.Now,
                CreatedBy = adminName,
                CreationSource = "Manual Add",
                UpdatedAt = DateTime.Now,
                UpdatedBy = adminName
            };

            var result = await _userManager.CreateAsync(user, dto.Password);

            if (result.Succeeded)
            {
                await conn.ExecuteAsync(@"
                    UPDATE AspNetUsers 
                    SET FullName = @FullName,
                        DepartmentId = @DepartmentId,
                        CreatedAt = ISNULL(CreatedAt, GETDATE()),
                        CreatedBy = @admin,
                        CreationSource = 'Manual Add',
                        UpdatedAt = GETDATE(),
                        UpdatedBy = @admin
                    WHERE Id = @UserId", 
                    new { FullName = dto.UserName, DepartmentId = user.DepartmentId, admin = adminName, UserId = user.Id });

                var role = string.IsNullOrEmpty(dto.RoleName) ? "User" : dto.RoleName;

                // Enforce English Only
                if (System.Text.RegularExpressions.Regex.IsMatch(role, @"\p{IsArabic}") || role.Contains("صيدلي") || role.Contains("مساعد"))
                {
                    return Json(new { success = false, message = "Arabic roles are no longer supported. Please use English (e.g., Pharmacist, Assistant)." });
                }

                if (!await _roleManager.RoleExistsAsync(role))
                {
                    await _roleManager.CreateAsync(new IdentityRole(role));
                }
                await _userManager.AddToRoleAsync(user, role);

                int assignedExamsCount = 0;
                var selectedExamIds = (weeklyExamIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
                if (selectedExamIds.Any() && !string.Equals(role.Trim(), "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    string assignSelectedSql = @"
                        INSERT INTO ExamAssignments (ExamId, StudentId, ScheduledStartTime, ScheduledEndTime, IsEmailSent)
                        SELECT E.Id, @UserId, ISNULL(E.StartTime, GETDATE()), ISNULL(E.EndTime, DATEADD(day, 7, GETDATE())), 0
                        FROM Exams E WITH(NOLOCK)
                        WHERE E.Id IN @ExamIds
                          AND NOT EXISTS (
                              SELECT 1 FROM ExamAssignments EA WITH(NOLOCK)
                              WHERE EA.ExamId = E.Id AND EA.StudentId = @UserId
                          );";
                    assignedExamsCount = await conn.ExecuteAsync(assignSelectedSql, new { UserId = user.Id, ExamIds = selectedExamIds });
                }

                var newUser = await _examService.GetUserWithRoleByIdAsync(user.Id);

                DispatchWelcomeEmailInBackground(
                    dto.Email,
                    dto.UserName,
                    cleanCode,
                    dto.Password,
                    newUser?.BranchName,
                    role,
                    "Welcome_ManualAdd");

                string addMsg = assignedExamsCount > 0
                    ? $"تمت إضافة {dto.UserName}، إرسال الإيميل الترحيبي، وإسناد {assignedExamsCount} امتحان Weekly بنجاح."
                    : $"تمت إضافة {dto.UserName} وإرسال الإيميل الترحيبي بنجاح.";
                return Json(new { success = true, user = newUser, assignedExamsCount = assignedExamsCount, message = addMsg });
            }
            else
            {
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                return Json(new { success = false, message = "Failed to add user: " + errors });
            }
        }




        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportUsersFromExcel(IFormFile excelFile, string connectionId, bool sendWelcomeEmails = false, string importMode = "add", List<int>? weeklyExamIds = null)
        {
            if (excelFile == null || excelFile.Length == 0)
            {
                return Json(new { success = false, message = "Please upload an Excel file." });
            }

            var successAddCount = 0;
            var successEditCount = 0;
            var assignedExamsUsersCount = 0;
            var selectedWeeklyExamIds = (weeklyExamIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();
            var errorLines = new List<string>();
            const string fallbackRoleName = "User";

            string mode = (importMode ?? "add").Trim().ToLowerInvariant();
            bool isAddOnly = mode == "add" || mode == "addonly";
            bool isEditOnly = mode == "edit" || mode == "editonly";
            bool isAddAndEdit = mode == "add_edit" || mode == "addedit" || mode == "upsert" || mode == "all";

            try
            {
                using var memoryStream = new MemoryStream();
                await excelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null) return Json(new { success = false, message = "Excel file has no worksheets." });

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                // Try to find the header row in the first 3 rows
                for (int r = 1; r <= 3; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val)) headers[val] = col;
                    }
                    if (headers.ContainsKey("Email") || headers.ContainsKey("UserCode") || headers.ContainsKey("UserName")) { headerRow = r; break; }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    // 1. Exact match first
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    // 2. Normalized match (remove spaces, underscores, dashes)
                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                var colUserName = GetCol("UserName", "Username", "User Name", "Name", "FullName", "Full Name", "الاسم", "اسم المستخدم", "اسم المتدرب", "اسم الموظف", "اسم الطالب");
                var colEmail = GetCol("Email", "E-mail", "Mail", "البريد", "البريد الإلكتروني", "البريد الالكتروني", "الايميل", "الميل");
                var colPassword = GetCol("Password", "Pass", "كلمة المرور", "الباسورد", "الرقم السري");
                var colPhone = GetCol("Phone", "PhoneNumber", "Phone Number", "Mobile", "الهاتف", "التليفون", "الموبايل", "رقم الهاتف", "رقم الموبايل");
                var colRoleName = GetCol("RoleName", "Role", "الوظيفة", "الدور", "المسمى الوظيفي", "الوظيفه", "التصنيف");
                var colUserCode = GetCol("UserCode", "User Code", "Code", "الكود", "كود", "كود المستخدم", "كود الموظف", "كود المتدرب");
                var colBranchName = GetCol("BranchCode", "BranchName", "Branch Name", "Branch Code", "Branch", "Location", "الفرع", "كود الفرع", "اسم الفرع", "فرع", "المنطقة");
                var colCertificateCode = GetCol("CertificateCode", "Certificate Code", "Certificate", "كود الشهادة", "الشهادة");
                var colshiftid = GetCol("ShiftIdentity", "ShiftId", "Shift Id", "Shift Identity", "Shift Name", "ShiftName", "Shift", "ShieftId", "Shift Window", "الشفت", "اسم الشفت", "كود الشفت", "الوردية", "فترة العمل");
                var colShiftStart = GetCol("ShiftStartTime", "StartTime", "Start Time", "وقت البداية", "بداية الشيفت", "بداية الشفت", "من");
                var colShiftEnd = GetCol("ShiftEndTime", "EndTime", "End Time", "وقت النهاية", "نهاية الشيفت", "نهاية الشفت", "إلى", "الى");
                var colDepartment = GetCol("Department", "DepartmentName", "Dept", "القسم", "اسم القسم", "التخصص");

                var missingColumns = new List<string>();
                if (colUserCode == null) missingColumns.Add("UserCode (كود الموظف - إلزامي)");
                if (colUserName == null) missingColumns.Add("UserName / FullName (اسم الموظف - إلزامي)");
                if (colEmail == null) missingColumns.Add("Email (البريد الإلكتروني - إلزامي)");
                if (colPhone == null) missingColumns.Add("Phone (رقم الهاتف - إلزامي)");
                if (colRoleName == null) missingColumns.Add("RoleName (الوظيفة - إلزامي)");
                if (colBranchName == null) missingColumns.Add("BranchCode / BranchName (كود الفرع أو اسم الفرع - إلزامي)");
                if (colshiftid == null) missingColumns.Add("ShiftIdentity / ShiftId (كود الشفت أو رقم الشفت - إلزامي)");

                if (missingColumns.Any())
                {
                    var missingStr = string.Join("<br/>• ", missingColumns);
                    return Json(new { 
                        success = false, 
                        message = $"الملف المرفوع تنقصه الأعمدة الإلزامية التالية أو لم يتم التعرف عليها في الشيت:<br/><br/>" +
                                  $"<div class='text-right text-rose-600 font-bold p-3 bg-rose-50 rounded-xl border border-rose-200'>• {missingStr}</div><br/>" +
                                  "يرجى العلم أن <b>كافة الحقول إلزامية ولا يمكن رفع الشيت بدونها</b> (كود الموظف، الاسم، البريد، رقم الهاتف، الوظيفة، الفرع، والشفت).<br/>" +
                                  "حقل القسم (<b>Department</b>) هو الحقل الوحيد الاختياري."
                    });
                }

                var deptList = (await _examService.GetAllDepartmentsAsync()).ToList();

                var branchList = (await _examService.GetAllBranchesAsync())
                    .Select(b => (
                        Id: int.TryParse(b.Id, out var bid) ? bid : 0,
                        Name: (b.BranchName ?? "").Trim(),
                        Code: (b.BranchCode ?? "").Trim()))
                    .Where(b => b.Id > 0 && (!string.IsNullOrEmpty(b.Name) || !string.IsNullOrEmpty(b.Code)))
                    .ToList();

                var allShifts = (await _examService.GetAllShiftsAsync()).ToList();

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                var branchIdByExcelValue = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
                var shiftIdByExcelValue = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
                var seenUserCodesInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var seenEmailsInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;
                string adminName = User.Identity?.Name ?? "Admin";

                // --- Loop Rows ---
                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var rawUserCode = colUserCode != null ? worksheet.Cell(row, colUserCode.Value).Value.ToString()?.Trim() : null;
                    var email = colEmail != null ? worksheet.Cell(row, colEmail.Value).Value.ToString()?.Trim() : null;
                    var rawUserName = colUserName != null ? worksheet.Cell(row, colUserName.Value).Value.ToString()?.Trim() : null;

                    if (string.IsNullOrWhiteSpace(rawUserCode) && string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(rawUserName))
                    {
                        continue; // Skip blank row
                    }

                    try
                    {
                        // 1. UserCode Processing & Validation (Mandatory for all modes)
                        string cleanUserCode = null;
                        if (!string.IsNullOrWhiteSpace(rawUserCode))
                        {
                            cleanUserCode = rawUserCode.Trim();
                            if (double.TryParse(cleanUserCode, out var ucNum))
                            {
                                cleanUserCode = ((long)ucNum).ToString();
                            }
                        }

                        if (string.IsNullOrWhiteSpace(cleanUserCode))
                        {
                            errorLines.Add($"Row {row}: كود الموظف (UserCode) غير موجود للموظف '{rawUserName ?? email}'. كود الموظف إلزامي لجميع العمليات. تم تخطي الصف.");
                            continue;
                        }

                        if (seenUserCodesInFile.Contains(cleanUserCode))
                        {
                            errorLines.Add($"Row {row}: كود الموظف '{cleanUserCode}' مكرر أكثر من مرة داخل نفس ملف الإكسل المرفوع. تم تخطي الصف.");
                            continue;
                        }
                        seenUserCodesInFile.Add(cleanUserCode);

                        // 2. Check Database Existence by UserCode
                        var existingByCode = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                            SELECT TOP 1 Id, UserName, FullName, Email, PhoneNumber, UserCode, BranchId, ShiftId, DepartmentId 
                            FROM AspNetUsers 
                            WHERE LTRIM(RTRIM(UserCode)) = @Code 
                               OR (TRY_CAST(UserCode AS BIGINT) IS NOT NULL 
                                   AND TRY_CAST(@Code AS BIGINT) IS NOT NULL 
                                   AND TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT))",
                            new { Code = cleanUserCode });

                        // 3. Mode Evaluation
                        if (isAddOnly && existingByCode != null)
                        {
                            string existingName = existingByCode.FullName ?? existingByCode.UserName ?? "";
                            errorLines.Add($"Row {row}: كود الموظف '{cleanUserCode}' موجود مسبقاً في النظام ومسجل باسم ({existingName}). تم تخطي الصف (وضع الإضافة فقط).");
                            continue;
                        }

                        if (isEditOnly && existingByCode == null)
                        {
                            errorLines.Add($"Row {row}: كود الموظف '{cleanUserCode}' غير موجود في النظام. تم تخطي الصف (وضع التعديل فقط - يرجى إضافته أولاً).");
                            continue;
                        }

                        bool isEditingThisRow = existingByCode != null;

                        // 4. Resolve & Strictly Validate Fields (All mandatory except Department)
                        // A. User Name / Full Name (Mandatory)
                        if (string.IsNullOrWhiteSpace(rawUserName))
                        {
                            errorLines.Add($"Row {row}: اسم الموظف (UserName / FullName) إلزامي ولا يمكن تركه فارغاً للموظف كود '{cleanUserCode}'. تم تخطي الصف.");
                            continue;
                        }
                        var userName = rawUserName.Replace(" ", "_");

                        // B. Email (Mandatory)
                        if (string.IsNullOrWhiteSpace(email))
                        {
                            errorLines.Add($"Row {row}: البريد الإلكتروني (Email) إلزامي ولا يمكن تركه فارغاً للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        // C. Phone (Mandatory)
                        var phone = colPhone != null ? worksheet.Cell(row, colPhone.Value).Value.ToString()?.Trim() : null;
                        if (string.IsNullOrWhiteSpace(phone))
                        {
                            errorLines.Add($"Row {row}: رقم الهاتف (Phone) إلزامي ولا يمكن تركه فارغاً للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        // D. Role (Mandatory)
                        var roleName = colRoleName != null ? worksheet.Cell(row, colRoleName.Value).Value.ToString()?.Trim() : (isEditingThisRow ? (string)existingByCode.RoleName : fallbackRoleName);
                        if (string.IsNullOrWhiteSpace(roleName))
                        {
                            errorLines.Add($"Row {row}: المسمى الوظيفي (RoleName) إلزامي ولا يمكن تركه فارغاً للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        // Role validation (English only)
                        bool hasArabic = System.Text.RegularExpressions.Regex.IsMatch(roleName, @"\p{IsArabic}");
                        if (hasArabic || roleName.Contains("صيدلي") || roleName.Contains("مساعد"))
                        {
                            errorLines.Add($"Row {row}: الوظيفة '{roleName}' يجب أن تكون بالإنجليزية (مثل Pharmacist أو Assistant). تم تخطي الصف.");
                            continue;
                        }

                        var password = colPassword != null ? worksheet.Cell(row, colPassword.Value).Value.ToString()?.Trim() : null;

                        // E. Branch (Mandatory and must resolve to valid branch)
                        var branchRaw = colBranchName != null ? worksheet.Cell(row, colBranchName.Value).Value.ToString()?.Trim() : null;
                        if (string.IsNullOrWhiteSpace(branchRaw))
                        {
                            errorLines.Add($"Row {row}: خانة الفرع (BranchCode / BranchName) إلزامية ولا يمكن تركها فارغة للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }
                        int? bId = null;
                        if (!branchIdByExcelValue.TryGetValue(branchRaw, out bId))
                        {
                            bId = BranchNameResolver.ResolveBranchId(branchRaw, branchList);
                            branchIdByExcelValue[branchRaw] = bId;
                        }
                        if (!bId.HasValue || bId.Value <= 0)
                        {
                            errorLines.Add($"Row {row}: الفرع '{branchRaw}' غير موجود أو غير معتمد في النظام للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        // F. Shift (MANDATORY - match existing by Id/Name OR by exact StartTime & EndTime; auto-create only if no shift matches)
                        var shiftRaw = colshiftid != null ? worksheet.Cell(row, colshiftid.Value).Value.ToString()?.Trim() : null;
                        TimeSpan? parsedShiftStart = null;
                        TimeSpan? parsedShiftEnd = null;
                        if (colShiftStart != null && TryParseExcelTime(worksheet.Cell(row, colShiftStart.Value), out var psStart))
                            parsedShiftStart = psStart;
                        if (colShiftEnd != null && TryParseExcelTime(worksheet.Cell(row, colShiftEnd.Value), out var psEnd))
                            parsedShiftEnd = psEnd;

                        if (string.IsNullOrWhiteSpace(shiftRaw) && (!parsedShiftStart.HasValue || !parsedShiftEnd.HasValue))
                        {
                            errorLines.Add($"Row {row}: خانة الشفت (ShiftIdentity / ShiftId) إلزامية ولا يمكن تركها فارغة للموظف '{rawUserName}' (كود: {cleanUserCode}). يرجى تحديد شفت معتمد. تم تخطي الصف.");
                            continue;
                        }
                        int? sId = null;
                        string shiftCacheKey = $"{shiftRaw ?? ""}|{parsedShiftStart?.ToString(@"hh\:mm") ?? ""}|{parsedShiftEnd?.ToString(@"hh\:mm") ?? ""}";
                        if (!shiftIdByExcelValue.TryGetValue(shiftCacheKey, out sId))
                        {
                            var resolved = await ResolveOrCreateShiftByWindowAsync(conn, allShifts, shiftRaw, parsedShiftStart, parsedShiftEnd, autoCreateIfMissing: true);
                            sId = resolved.ShiftId;
                            shiftIdByExcelValue[shiftCacheKey] = sId;
                        }
                        if (!sId.HasValue || sId.Value <= 0)
                        {
                            errorLines.Add($"Row {row}: الشفت '{shiftRaw}' غير موجود أو غير معتمد في النظام للموظف '{rawUserName}' (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        // G. Department (OPTIONAL per business requirement)
                        var rawDept = colDepartment != null ? worksheet.Cell(row, colDepartment.Value).Value.ToString()?.Trim() : null;
                        int? deptId = null;
                        if (!string.IsNullOrWhiteSpace(rawDept))
                        {
                            var matchedDept = deptList.FirstOrDefault(d => 
                                string.Equals(d.Name, rawDept, StringComparison.OrdinalIgnoreCase) ||
                                (d.Code != null && string.Equals(d.Code, rawDept, StringComparison.OrdinalIgnoreCase)) ||
                                (int.TryParse(rawDept, out var parsedDid) && d.Id == parsedDid));
                            if (matchedDept != null)
                            {
                                deptId = matchedDept.Id;
                            }
                        }

                        var certCode = colCertificateCode != null ? worksheet.Cell(row, colCertificateCode.Value).Value.ToString()?.Trim() : null;

                        // =========================================================================
                        // --- CASE A: EDIT EXISTING USER ---
                        // =========================================================================
                        if (isEditingThisRow)
                        {
                            string existingUserId = (string)existingByCode.Id;

                            // Check email uniqueness if email provided and changing
                            bool canUpdateEmail = false;
                            if (!string.IsNullOrWhiteSpace(email))
                            {
                                string curEmail = (string)(existingByCode.Email ?? "");
                                if (!curEmail.Equals(email, StringComparison.OrdinalIgnoreCase))
                                {
                                    var emailTaken = await conn.QueryFirstOrDefaultAsync<string>(@"
                                        SELECT TOP 1 Id FROM AspNetUsers 
                                        WHERE LOWER(LTRIM(RTRIM(Email))) = LOWER(@Email) AND Id <> @Id",
                                        new { Email = email, Id = existingUserId });
                                    if (emailTaken != null)
                                    {
                                        errorLines.Add($"Row {row}: تنبيه لكود '{cleanUserCode}': الإيميل '{email}' مستخدم لحساب آخر في النظام، تم الإبقاء على الإيميل السابق وتحديث باقي البيانات.");
                                    }
                                    else
                                    {
                                        canUpdateEmail = true;
                                    }
                                }
                            }

                            // Update user in AspNetUsers
                            await conn.ExecuteAsync(@"
                                UPDATE AspNetUsers 
                                SET FullName = CASE WHEN @FullName IS NOT NULL AND LTRIM(RTRIM(@FullName)) <> '' THEN @FullName ELSE FullName END,
                                    UserName = CASE WHEN @UserName IS NOT NULL AND LTRIM(RTRIM(@UserName)) <> '' THEN @UserName ELSE UserName END,
                                    Email = CASE WHEN @CanUpdateEmail = 1 THEN @Email ELSE Email END,
                                    NormalizedEmail = CASE WHEN @CanUpdateEmail = 1 THEN UPPER(@Email) ELSE NormalizedEmail END,
                                    PhoneNumber = CASE WHEN @Phone IS NOT NULL AND LTRIM(RTRIM(@Phone)) <> '' THEN @Phone ELSE PhoneNumber END,
                                    BranchId = CASE WHEN @BranchId IS NOT NULL AND @BranchId > 0 THEN @BranchId ELSE BranchId END,
                                    ShiftId = CASE WHEN @ShiftId IS NOT NULL AND @ShiftId > 0 THEN @ShiftId ELSE ShiftId END,
                                    DepartmentId = CASE WHEN @DeptId IS NOT NULL AND @DeptId > 0 THEN @DeptId ELSE DepartmentId END,
                                    CertificateCode = CASE WHEN @CertCode IS NOT NULL AND LTRIM(RTRIM(@CertCode)) <> '' THEN @CertCode ELSE CertificateCode END,
                                    UpdatedAt = GETDATE(),
                                    UpdatedBy = @AdminName
                                WHERE Id = @UserId",
                                new {
                                    FullName = !string.IsNullOrWhiteSpace(rawUserName) ? rawUserName : null,
                                    UserName = !string.IsNullOrWhiteSpace(userName) ? userName : null,
                                    CanUpdateEmail = canUpdateEmail ? 1 : 0,
                                    Email = email,
                                    Phone = phone,
                                    BranchId = bId,
                                    ShiftId = sId,
                                    DeptId = deptId,
                                    CertCode = certCode,
                                    AdminName = adminName,
                                    UserId = existingUserId
                                });

                            // Update Role if provided
                            if (!string.IsNullOrWhiteSpace(roleName))
                            {
                                var appUser = await _userManager.FindByIdAsync(existingUserId);
                                if (appUser != null)
                                {
                                    if (!await _roleManager.RoleExistsAsync(roleName))
                                    {
                                        await _roleManager.CreateAsync(new IdentityRole(roleName));
                                    }
                                    var curRoles = await _userManager.GetRolesAsync(appUser);
                                    if (!curRoles.Contains(roleName, StringComparer.OrdinalIgnoreCase))
                                    {
                                        if (curRoles.Any()) await _userManager.RemoveFromRolesAsync(appUser, curRoles);
                                        await _userManager.AddToRoleAsync(appUser, roleName);
                                    }
                                }
                            }

                            // Update Password if explicitly provided and not default placeholder
                            if (!string.IsNullOrWhiteSpace(password) && password != "TempPass@123")
                            {
                                var appUser = await _userManager.FindByIdAsync(existingUserId);
                                if (appUser != null)
                                {
                                    var token = await _userManager.GeneratePasswordResetTokenAsync(appUser);
                                    await _userManager.ResetPasswordAsync(appUser, token, password);
                                }
                            }

                            successEditCount++;
                            continue; // Done with editing this row
                        }

                        // =========================================================================
                        // --- CASE B: ADD NEW USER ---
                        // =========================================================================
                        if (string.IsNullOrWhiteSpace(email))
                        {
                            errorLines.Add($"Row {row}: البريد الإلكتروني إلزامي لإضافة موظف جديد (كود: {cleanUserCode}). تم تخطي الصف.");
                            continue;
                        }

                        if (seenEmailsInFile.Contains(email))
                        {
                            errorLines.Add($"Row {row}: البريد الإلكتروني '{email}' مكرر داخل نفس ملف الإكسل المرفوع. تم تخطي الصف.");
                            continue;
                        }

                        var existingByEmail = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                            SELECT TOP 1 Id, UserName, FullName, Email, UserCode 
                            FROM AspNetUsers 
                            WHERE LOWER(LTRIM(RTRIM(Email))) = LOWER(@Email)",
                            new { Email = email });

                        if (existingByEmail != null)
                        {
                            string existingName = existingByEmail.FullName ?? existingByEmail.UserName ?? "";
                            errorLines.Add($"Row {row}: البريد الإلكتروني '{email}' موجود مسبقاً في النظام ومسجل باسم ({existingName}). تم تخطي الصف.");
                            continue;
                        }

                        if (!bId.HasValue || bId.Value <= 0)
                        {
                            errorLines.Add($"Row {row}: الفرع '{branchRaw}' غير موجود في النظام للموظف '{userName ?? email}' (كود: {cleanUserCode}). لا يمكن إضافة موظف بفرع غير معتمد. تم تخطي الصف.");
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(roleName)) roleName = fallbackRoleName;
                        if (string.IsNullOrWhiteSpace(password)) password = "TempPass@123";

                        seenEmailsInFile.Add(email);

                        var user = new ApplicationUser
                        {
                            UserName = userName ?? email,
                            FullName = !string.IsNullOrWhiteSpace(rawUserName) ? rawUserName : null,
                            Email = email,
                            PhoneNumber = phone,
                            UserCode = cleanUserCode,
                            CertificateCode = certCode,
                            BranchId = bId.Value,
                            ShiftId = sId,
                            DepartmentId = deptId,
                            IsActive = true,
                            CreatedAt = DateTime.Now,
                            CreatedBy = adminName,
                            CreationSource = "Upload File",
                            UpdatedAt = DateTime.Now,
                            UpdatedBy = adminName
                        };
                        var res = await _userManager.CreateAsync(user, password);
                        if (!res.Succeeded) { errorLines.Add($"Row {row}: {res.Errors.First().Description}"); continue; }

                        await conn.ExecuteAsync(@"
                            UPDATE AspNetUsers 
                            SET ShiftId = CASE WHEN @sid IS NOT NULL THEN @sid ELSE ShiftId END,
                                DepartmentId = CASE WHEN @did IS NOT NULL THEN @did ELSE DepartmentId END,
                                CreatedAt = ISNULL(CreatedAt, GETDATE()),
                                CreatedBy = ISNULL(CreatedBy, @admin),
                                CreationSource = ISNULL(CreationSource, 'Upload File'),
                                UpdatedAt = GETDATE(),
                                UpdatedBy = @admin
                            WHERE Email = @em", new { sid = sId, did = deptId, admin = adminName, em = email });

                        // Role should already exist. We won't auto-create Arabic roles anymore.
                        if (!await _roleManager.RoleExistsAsync(roleName)) 
                        {
                            await _roleManager.CreateAsync(new IdentityRole(roleName));
                        }
                        if (!await _userManager.IsInRoleAsync(user, roleName)) await _userManager.AddToRoleAsync(user, roleName);

                        if (selectedWeeklyExamIds.Any() && !string.Equals(roleName.Trim(), "Admin", StringComparison.OrdinalIgnoreCase))
                        {
                            string assignSelectedSql = @"
                                INSERT INTO ExamAssignments (ExamId, StudentId, ScheduledStartTime, ScheduledEndTime, IsEmailSent)
                                SELECT E.Id, @UserId, ISNULL(E.StartTime, GETDATE()), ISNULL(E.EndTime, DATEADD(day, 7, GETDATE())), 0
                                FROM Exams E WITH(NOLOCK)
                                WHERE E.Id IN @ExamIds
                                  AND NOT EXISTS (
                                      SELECT 1 FROM ExamAssignments EA WITH(NOLOCK)
                                      WHERE EA.ExamId = E.Id AND EA.StudentId = @UserId
                                  );";
                            var assignedRows = await conn.ExecuteAsync(assignSelectedSql, new { UserId = user.Id, ExamIds = selectedWeeklyExamIds });
                            if (assignedRows > 0) assignedExamsUsersCount++;
                        }

                        if (sendWelcomeEmails)
                        {
                            var matchedBranchName = branchList.FirstOrDefault(b => b.Id == bId.Value).Name;
                            DispatchWelcomeEmailInBackground(
                                email,
                                !string.IsNullOrWhiteSpace(rawUserName) ? rawUserName : (userName ?? email),
                                cleanUserCode,
                                password,
                                matchedBranchName,
                                roleName,
                                "Welcome_ExcelImport");
                        }

                        successAddCount++;
                    }
                    catch (Exception ex)
                    {
                        errorLines.Add($"Row {row}: Error - {ex.Message}");
                    }
                }

                int totalSuccess = successAddCount + successEditCount;

                var debugInfo = new List<string> {
                    $"SuccessAddCount: {successAddCount}",
                    $"SuccessEditCount: {successEditCount}",
                    $"TotalSuccess: {totalSuccess}",
                    $"Mode: {mode}",
                    $"HeaderRow: {headerRow}",
                    $"LastRow: {lastRow}"
                };
                System.IO.File.WriteAllLines("import_debug.txt", debugInfo.Concat(errorLines));
                
                string finalMsg;
                if (totalSuccess == 0 && errorLines.Any())
                {
                    finalMsg = isEditOnly
                        ? "لم يتم تعديل أي موظف. يرجى مراجعة تفاصيل الملاحظات والقيود أدناه."
                        : (isAddOnly ? "لم تتم إضافة أي موظف. يرجى مراجعة تفاصيل الأخطاء والقيود أدناه." : "لم يتم تنفيذ أي عملية إضافة أو تعديل. يرجى مراجعة الملاحظات أدناه.");
                }
                else if (errorLines.Any())
                {
                    if (successAddCount > 0 && successEditCount > 0)
                        finalMsg = $"تمت إضافة {successAddCount} موظف جديد وتعديل بيانات {successEditCount} موظف حالي بنجاح، مع تخطي بعض الصفوف لوجود ملاحظات.";
                    else if (successEditCount > 0)
                        finalMsg = $"تم تعديل بيانات {successEditCount} موظف بنجاح، مع تخطي بعض الصفوف لوجود ملاحظات.";
                    else
                        finalMsg = $"تمت إضافة {successAddCount} موظف بنجاح، مع تخطي الصفوف التي بها تعارضات.";
                }
                else
                {
                    if (successAddCount > 0 && successEditCount > 0)
                        finalMsg = $"تمت إضافة {successAddCount} موظف جديد وتعديل بيانات {successEditCount} موظف بنجاح.";
                    else if (successEditCount > 0)
                        finalMsg = $"تم تعديل بيانات {successEditCount} موظف بنجاح.";
                    else
                        finalMsg = $"تمت إضافة {successAddCount} موظف بنجاح.";
                }

                if (assignedExamsUsersCount > 0)
                {
                    finalMsg += $" (وتم إسناد امتحان الـ Weekly لـ {assignedExamsUsersCount} موظف جديد)";
                }

                return Json(new { 
                    success = true, 
                    message = finalMsg, 
                    errors = errorLines, 
                    count = totalSuccess,
                    addedCount = successAddCount,
                    editedCount = successEditCount,
                    assignedExamsUsersCount = assignedExamsUsersCount
                });
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText("import_debug.txt", "General Error: " + ex.ToString());
                return Json(new { success = false, message = "General Error: " + ex.Message });
            }
        }

        //        [HttpPost]
        //        [ValidateAntiForgeryToken]
        //        public async Task<IActionResult> ImportUsersFromExcel(IFormFile excelFile)
        //        {
        //            if (excelFile == null || excelFile.Length == 0)
        //            {
        //                TempData["ErrorMessage"] = "Please upload an Excel file.";
        //                return RedirectToAction(nameof(AllUsers));
        //            }

        //            var successCount = 0;
        //            var errorLines = new List<string>();

        //            // Default role if the excel doesn't include RoleName.
        //            const string fallbackRoleName = "User";

        //            using var memoryStream = new MemoryStream();
        //            await excelFile.CopyToAsync(memoryStream);
        //            memoryStream.Position = 0;

        //            using var workbook = new XLWorkbook(memoryStream);
        //            var worksheet = workbook.Worksheets.FirstOrDefault();
        //            if (worksheet == null)
        //            {
        //                TempData["ErrorMessage"] = "Excel file has no worksheets.";
        //                return RedirectToAction(nameof(AllUsers));
        //            }

        //            var headerRowNumber = 1;
        //            var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
        //            var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 1;

        //            // Build header->columnIndex map (case-insensitive).
        //            var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        //            for (int col = 1; col <= lastColumn; col++)
        //            {
        //                var header = worksheet.Cell(headerRowNumber, col).GetString()?.Trim();
        //                if (!string.IsNullOrWhiteSpace(header) && !headers.ContainsKey(header))
        //                {
        //                    headers[header] = col;
        //                }
        //            }

        //            int? GetCol(params string[] possibleNames)
        //            {
        //                foreach (var name in possibleNames)
        //                {
        //                    if (headers.TryGetValue(name, out var colIndex))
        //                        return colIndex;
        //                }
        //                return null;
        //            }

        //            // Expected headers (you can change column names in your Excel and this code will still work as long as they match these keys).
        //            var colUserName = GetCol("UserName", "Username", "Name");
        //            var colEmail = GetCol("Email", "E-mail", "Mail");
        //            var colPassword = GetCol("Password", "Pass");
        //            var colPhone = GetCol("Phone", "PhoneNumber", "Mobile");
        //            var colRoleName = GetCol("RoleName", "Role");
        //            var colUserCode = GetCol("UserCode", "Code");
        //            var colBranchName = GetCol("BranchName", "Branch", "Location");
        //            var colCertificateCode = GetCol("CertificateCode", "Certificate");

        //            // If Email is missing from Excel headers, we can't proceed.
        //            if (colEmail == null)
        //            {
        //                TempData["ErrorMessage"] = "Excel must have an 'Email' column in the first row (header row).";
        //                return RedirectToAction(nameof(AllUsers));
        //            }

        //            using var conn = new SqlConnection(_connectionString);
        //            await conn.OpenAsync();

        //            // Cache branch ids by name to reduce repeated queries.
        //            var branchNameToIdCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        //            int? TryGetBranchId(string branchName)
        //            {
        //                if (string.IsNullOrWhiteSpace(branchName))
        //                    return null;

        //                if (branchNameToIdCache.TryGetValue(branchName.Trim(), out var cached))
        //                    return cached;

        //                // Branches table is expected to exist in dbo.Branches with columns Id and BranchName.
        //                var id = conn.ExecuteScalar<int?>(
        //                    "SELECT TOP 1 Id FROM dbo.Branches WHERE BranchName = @BranchName;",
        //                    new { BranchName = branchName.Trim() });

        //                if (id.HasValue)
        //                    branchNameToIdCache[branchName.Trim()] = id.Value;

        //                return id;
        //            }

        //            // Update optional user columns only if those columns exist in your DB.
        //            async Task UpdateIfColumnExistsAsync(string columnName, object value, string userId)
        //            {
        //                // No-OP if the column does not exist.
        //                var sql = $@"
        //IF COL_LENGTH('dbo.AspNetUsers', @ColumnName) IS NOT NULL
        //BEGIN
        //    UPDATE dbo.AspNetUsers
        //    SET [{columnName}] = @Value
        //    WHERE Id = @UserId;
        //END";
        //                await conn.ExecuteAsync(sql, new { ColumnName = columnName, Value = value, UserId = userId });
        //            }

        //            for (int row = headerRowNumber + 1; row <= lastRow; row++)
        //            {
        //                var email = worksheet.Cell(row, colEmail.Value).GetString()?.Trim();
        //                if (string.IsNullOrWhiteSpace(email))
        //                    continue;

        //                var userName = colUserName != null ? worksheet.Cell(row, colUserName.Value).GetString()?.Trim() : null;
        //                var password = colPassword != null ? worksheet.Cell(row, colPassword.Value).GetString() : null;
        //                var phone = colPhone != null ? worksheet.Cell(row, colPhone.Value).GetString()?.Trim() : null;
        //                var roleName = colRoleName != null ? worksheet.Cell(row, colRoleName.Value).GetString()?.Trim() : null;
        //                var userCode = colUserCode != null ? worksheet.Cell(row, colUserCode.Value).GetString()?.Trim() : null;
        //                var branchName = colBranchName != null ? worksheet.Cell(row, colBranchName.Value).GetString()?.Trim() : null;
        //                var certificateCode = colCertificateCode != null ? worksheet.Cell(row, colCertificateCode.Value).GetString()?.Trim() : null;

        //                // If role is missing in the row, fall back to a safe default.
        //                roleName = string.IsNullOrWhiteSpace(roleName) ? fallbackRoleName : roleName;

        //                try
        //                {
        //                    var user = await _userManager.FindByEmailAsync(email);
        //                    if (user == null)
        //                    {
        //                        if (string.IsNullOrWhiteSpace(userName))
        //                        {
        //                            errorLines.Add($"Row {row}: UserName is required when creating a new user (Email={email}).");
        //                            continue;
        //                        }

        //                        if (string.IsNullOrWhiteSpace(password))
        //                        {
        //                            errorLines.Add($"Row {row}: Password is required for new users (Email={email}).");
        //                            continue;
        //                        }

        //                        user = new IdentityUser
        //                        {
        //                            UserName = userName,
        //                            Email = email,
        //                            PhoneNumber = phone
        //                        };

        //                        var createResult = await _userManager.CreateAsync(user, password);
        //                        if (!createResult.Succeeded)
        //                        {
        //                            var msg = string.Join("; ", createResult.Errors.Select(e => e.Description));
        //                            errorLines.Add($"Row {row}: Failed to create user (Email={email}). {msg}");
        //                            continue;
        //                        }

        //                        // Optional custom columns (UserCode/CertificateCode/BranchId) if they exist in your DB.
        //                        if (!string.IsNullOrWhiteSpace(userCode))
        //                            await UpdateIfColumnExistsAsync("UserCode", userCode, user.Id);
        //                        if (!string.IsNullOrWhiteSpace(certificateCode))
        //                            await UpdateIfColumnExistsAsync("CertificateCode", certificateCode, user.Id);

        //                        var branchId = TryGetBranchId(branchName);
        //                        if (branchId.HasValue)
        //                            await UpdateIfColumnExistsAsync("BranchId", branchId.Value, user.Id);
        //                    }
        //                    else
        //                    {
        //                        // Keep existing password if already exists; just update basic fields and re-assign role.
        //                        var updated = false;
        //                        if (!string.IsNullOrWhiteSpace(userName) && !string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase))
        //                        {
        //                            user.UserName = userName;
        //                            updated = true;
        //                        }

        //                        if (!string.IsNullOrWhiteSpace(phone) && !string.Equals(user.PhoneNumber, phone, StringComparison.OrdinalIgnoreCase))
        //                        {
        //                            user.PhoneNumber = phone;
        //                            updated = true;
        //                        }

        //                        if (updated)
        //                        {
        //                            var updateResult = await _userManager.UpdateAsync(user);
        //                            if (!updateResult.Succeeded)
        //                            {
        //                                var msg = string.Join("; ", updateResult.Errors.Select(e => e.Description));
        //                                errorLines.Add($"Row {row}: Failed to update user basic fields (Email={email}). {msg}");
        //                                continue;
        //                            }
        //                        }

        //                        if (!string.IsNullOrWhiteSpace(userCode))
        //                            await UpdateIfColumnExistsAsync("UserCode", userCode, user.Id);
        //                        if (!string.IsNullOrWhiteSpace(certificateCode))
        //                            await UpdateIfColumnExistsAsync("CertificateCode", certificateCode, user.Id);

        //                        var branchId = TryGetBranchId(branchName);
        //                        if (branchId.HasValue)
        //                            await UpdateIfColumnExistsAsync("BranchId", branchId.Value, user.Id);
        //                    }

        //                    // Ensure role is assigned (writes to AspNetUserRoles).
        //                    if (!string.IsNullOrWhiteSpace(roleName))
        //                    {
        //                        if (!await _roleManager.RoleExistsAsync(roleName))
        //                        {
        //                            await _roleManager.CreateAsync(new IdentityRole(roleName));
        //                        }

        //                        var currentRoles = await _userManager.GetRolesAsync(user);
        //                        foreach (var r in currentRoles)
        //                        {
        //                            if (!string.Equals(r, roleName, StringComparison.OrdinalIgnoreCase))
        //                            {
        //                                await _userManager.RemoveFromRoleAsync(user, r);
        //                            }
        //                        }

        //                        if (!currentRoles.Any(r => string.Equals(r, roleName, StringComparison.OrdinalIgnoreCase)))
        //                        {
        //                            await _userManager.AddToRoleAsync(user, roleName);
        //                        }
        //                    }

        //                    successCount++;
        //                }
        //                catch (System.Exception ex)
        //                {
        //                    errorLines.Add($"Row {row}: Unexpected error (Email={email}). {ex.Message}");
        //                }
        //            }

        //            if (errorLines.Count == 0)
        //            {
        //                TempData["SuccessMessage"] = $"Imported {successCount} users successfully.";
        //            }
        //            else
        //            {
        //                TempData["SuccessMessage"] = $"Imported {successCount} users. Some rows failed.";
        //                TempData["ErrorMessage"] = string.Join("\n", errorLines);
        //            }

        //            return RedirectToAction(nameof(AllUsers));
        //        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUserRole(string userId, string roleId, string? adminPassword)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(roleId))
            {
                return Json(new { success = false, message = "User and role are required." });
            }

            try
            {
                var targetRole = await _roleManager.FindByIdAsync(roleId);
                if (targetRole != null && string.Equals(targetRole.Name?.Trim(), "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    if (adminPassword != "123456")
                    {
                        return Json(new { success = false, message = "كلمة المرور غير صحيحة! لا يمكن منح صلاحية Admin بدون إدخال الرقم السري الصحيح." });
                    }
                }

                await _examService.UpdateUserRoleByIdAsync(userId, roleId);
                using var conn = new SqlConnection(_connectionString);
                await SyncSupervisorBranchesForRoleAsync(conn, userId, targetRole?.Name);
                await conn.ExecuteAsync("UPDATE AspNetUsers SET UpdatedAt = GETDATE(), UpdatedBy = @AdminName WHERE Id = @UserId", new { AdminName = User.Identity?.Name ?? "Admin", UserId = userId });
                return Json(new { success = true, message = "User role updated." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUserShift(string userId, int newShiftId)
        {
            if (string.IsNullOrWhiteSpace(userId) || newShiftId <= 0)
            {
                return Json(new { success = false, message = "User and shift are required." });
            }

            try
            {
                await _examService.UpdateUserShiftAsync(userId, newShiftId);
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("UPDATE AspNetUsers SET UpdatedAt = GETDATE(), UpdatedBy = @AdminName WHERE Id = @UserId", new { AdminName = User.Identity?.Name ?? "Admin", UserId = userId });
                return Json(new { success = true, message = "User shift updated." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUserDepartment(string userId, int? departmentId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Json(new { success = false, message = "User is required." });
            }

            try
            {
                int? cleanDeptId = (departmentId.HasValue && departmentId.Value > 0) ? departmentId.Value : null;
                await _examService.UpdateUserDepartmentAsync(userId, cleanDeptId);
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("UPDATE AspNetUsers SET UpdatedAt = GETDATE(), UpdatedBy = @AdminName WHERE Id = @UserId", new { AdminName = User.Identity?.Name ?? "Admin", UserId = userId });
                return Json(new { success = true, message = "User department updated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeactivateUser(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Json(new { success = false, message = "User ID is required." });
            }

            try
            {
                await _examService.DeactivateUserAsync(userId, User.Identity?.Name ?? "Admin");
                return Json(new { success = true, message = "User deactivated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ActivateUser(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Json(new { success = false, message = "User ID is required." });
            }

            try
            {
                await _examService.ActivateUserAsync(userId, User.Identity?.Name ?? "Admin");
                return Json(new { success = true, message = "User activated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> CloneExam([FromBody] CloneExamRequest request)
        {
            if (request == null || request.OldExamId <= 0)
            {
                return Json(new { success = false, message = "Invalid exam." });
            }

            if (request.NewEndTime <= request.NewStartTime)
            {
                return Json(new { success = false, message = "End time must be after start time." });
            }

            try
            {
                var newId = await _examService.CloneExamAsync(request.OldExamId, request.NewWaveId ?? 0, request.NewStartTime, request.NewEndTime, request.NewTitle);
                return Json(new { success = true, newExamId = newId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        public class CloneExamRequest
        {
            public int OldExamId { get; set; }
            public int? NewWaveId { get; set; }
            public DateTime NewStartTime { get; set; }
            public DateTime NewEndTime { get; set; }
            public string? NewTitle { get; set; }
        }

        [HttpGet]
        public async Task<IActionResult> GetUsersWithoutCertificate()
        {
            using (var connection = new SqlConnection(_connectionString))
            {
                const string sql = @"
                    SELECT U.Id, U.UserName, U.Email, U.UserCode, B.BranchName, B.City, U.BranchId, R.Name AS RoleName, U.CertificateCode
                    FROM AspNetUsers U WITH(NOLOCK)
                    LEFT JOIN Branches B WITH(NOLOCK) ON U.BranchId = B.Id
                    INNER JOIN AspNetUserRoles UR WITH(NOLOCK) ON U.Id = UR.UserId
                    INNER JOIN AspNetRoles R WITH(NOLOCK) ON UR.RoleId = R.Id
                    WHERE U.IsActive = 1
                    AND R.Name IN ('pharmacist', 'assistant')";

                var users = await connection.QueryAsync<UserDto>(sql);
                return Json(users);
            }
        }

        [HttpPost]
        public async Task<IActionResult> AssignUsersToWave(int waveId, [FromBody] System.Text.Json.JsonElement payload)
        {
            var userIds = new List<string>();
            bool sendEmail = true;
            string? customSubject = null;
            string? customBody = null;
            bool saveAsDefault = false;

            if (payload.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var el in payload.EnumerateArray())
                {
                    var s = el.GetString();
                    if (!string.IsNullOrEmpty(s)) userIds.Add(s);
                }
            }
            else if (payload.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                if (payload.TryGetProperty("userIds", out var idsProp) && idsProp.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var el in idsProp.EnumerateArray())
                    {
                        var s = el.GetString();
                        if (!string.IsNullOrEmpty(s)) userIds.Add(s);
                    }
                }
                if (payload.TryGetProperty("sendEmail", out var sendProp) && (sendProp.ValueKind == System.Text.Json.JsonValueKind.True || sendProp.ValueKind == System.Text.Json.JsonValueKind.False))
                {
                    sendEmail = sendProp.GetBoolean();
                }
                if (payload.TryGetProperty("customSubject", out var subProp) && subProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    customSubject = subProp.GetString();
                }
                if (payload.TryGetProperty("customBody", out var bodyProp) && bodyProp.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    customBody = bodyProp.GetString();
                }
                if (payload.TryGetProperty("saveAsDefault", out var saveProp) && (saveProp.ValueKind == System.Text.Json.JsonValueKind.True || saveProp.ValueKind == System.Text.Json.JsonValueKind.False))
                {
                    saveAsDefault = saveProp.GetBoolean();
                }
            }
            else
            {
                return BadRequest("Invalid request payload.");
            }

            if (!userIds.Any())
            {
                return BadRequest("No users selected.");
            }

            try
            {
                var siteLink = "http://41.33.149.186:5208";
                bool isAdmin = User.IsInRole("Admin");
                var assignedCount = await _examService.AssignUsersToWaveAsync(
                    waveId, userIds, siteLink, sendEmail, customSubject, customBody, saveAsDefault, autoApprove: isAdmin);
                return Ok(new { AssignedCount = assignedCount });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, error = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> BulkAssignWaveExams(int waveId, [FromBody] List<string> studentIds)
        {
            if (studentIds == null || !studentIds.Any())
            {
                return BadRequest("No students selected.");
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                // Get all active exams belonging to this wave
                var exams = await conn.QueryAsync<dynamic>(
                    "SELECT Id, StartTime, EndTime FROM Exams WHERE WaveId = @WaveId AND IsActive = 1", 
                    new { WaveId = waveId });

                int totalAssigned = 0;
                var siteUrl = "http://41.33.149.186:5208";
                
                foreach (var exam in exams)
                {
                    foreach (var studentId in studentIds)
                    {
                        try
                        {
                            await _examService.AssignExamToStudentAsync((int)exam.Id, studentId, (DateTime?)exam.StartTime, (DateTime?)exam.EndTime);
                            totalAssigned++;
                        }
                        catch (Exception)
                        {
                            // Suppress individual errors to allow processing the rest
                        }
                    }
                }

                return Ok(new { success = true, AssignedCount = totalAssigned, ExamsCount = exams.Count() });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { success = false, error = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportUsersToWaveFromExcel(int waveId, IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
            {
                return Json(new { success = false, message = "Please upload an Excel file." });
            }

            try
            {
                using var memoryStream = new MemoryStream();
                await excelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null) return Json(new { success = false, message = "Excel file has no worksheets." });

                var rows = worksheet.RowsUsed().Skip(1); // Assume row 1 is header
                var excelCodes = new List<string>();

                foreach (var row in rows)
                {
                    var val1 = row.Cell(1).Value.ToString().Trim();
                    var val2 = row.Cell(2).Value.ToString().Trim();

                    var code = "";
                    if (!string.IsNullOrWhiteSpace(val2) && double.TryParse(val2, out _))
                    {
                        code = val2;
                    }
                    else if (!string.IsNullOrWhiteSpace(val1) && double.TryParse(val1, out _))
                    {
                        code = val1;
                    }
                    else
                    {
                        code = !string.IsNullOrWhiteSpace(val2) ? val2 : val1;
                    }

                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        excelCodes.Add(code);
                    }
                }

                if (!excelCodes.Any())
                {
                    return Json(new { success = false, message = "No valid user codes found in the Excel sheet." });
                }

                using var conn = new SqlConnection(_connectionString);
                var matchedUsers = (await conn.QueryAsync<(string Id, string UserCode, string UserName)>(
                    "SELECT Id, UserCode, UserName FROM AspNetUsers WHERE UserCode IN @Codes",
                    new { Codes = excelCodes })).ToList();

                if (!matchedUsers.Any())
                {
                    return Json(new { success = false, message = "No matching users found in the system for the uploaded codes." });
                }

                var userIds = matchedUsers.Select(u => u.Id).ToList();
                var siteLink = "http://41.33.149.186:5208";
                var assignedCount = await _examService.AssignUsersToWaveAsync(waveId, userIds, siteLink);

                var userNamesList = string.Join(", ", matchedUsers.Select(u => u.UserName));
                return Json(new { 
                    success = true, 
                    message = $"Successfully assigned {assignedCount} users to the batch. Enrolled: {userNamesList}" 
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }
        [HttpGet]
        public async Task<IActionResult> getallcategories()
        {
            ViewBag.ExamTypes = await _examService.GetAllExamTypesAsync();
            var categories = await _examService.GetAllCategoriesAsync();
            return View(categories);
        }

        [HttpGet]
        public async Task<IActionResult> LectureTopics()
        {
            ViewBag.Categories = await _examService.GetAllCategoriesAsync();
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetCategoriesByExamType(int examTypeId)
        {
            var categories = await _examService.GetAllCategoriesAsync(examTypeId);
            return Json(categories);
        }

        [HttpGet]
        public async Task<IActionResult> GetTopicsByCategoryId(int categoryId)
        {
            var topics = await _examService.GetTopicsByCategoryAsync(categoryId);
            return Json(topics);
        }

        [HttpPost]
        public async Task<IActionResult> CreateTopic(string topicName, int categoryId)
        {
            if (string.IsNullOrEmpty(topicName)) return Json(new { success = false, message = "Topic name is required" });
            await _examService.CreateTopicAsync(topicName, categoryId);
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> UpdateTopic(int topicId, string topicName)
        {
            if (string.IsNullOrEmpty(topicName)) return Json(new { success = false, message = "Topic name is required" });
            await _examService.UpdateTopicAsync(topicId, topicName);
            return Json(new { success = true });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteTopic(int topicId)
        {
            await _examService.DeleteTopicAsync(topicId);
            return Json(new { success = true });
        }

        [HttpGet]
        public async Task<IActionResult> getallexamtypes()
        {
            var types = await _examService.getallexamtypes();
            return View(types);
        }

        [HttpPost]
        public async Task<IActionResult> createcategory(string catname, int? examTypeId = null)
        {
            if (string.IsNullOrEmpty(catname))
            {
                return Json(new { success = false, message = "Please enter category name." });
            }

            await _examService.Createnewcategory(catname, examTypeId);
            return Json(new { success = true, message = "Category added successfully." });
        }

        [HttpGet]
        public async Task<IActionResult> Structure()
        {
            ViewBag.Categories = await _examService.GetAllCategoriesAsync();
            ViewBag.ExamTypes = await _examService.getallexamtypes();
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> updatecategory(int id, string name, int? examTypeId = null)
        {
            if (string.IsNullOrEmpty(name)) return Json(new { success = false, message = "Name cannot be empty." });
            await _examService.UpdateCategoryAsync(id, name, examTypeId);
            return Json(new { success = true, message = "Category updated successfully." });
        }

        [HttpPost]
        public async Task<IActionResult> deletecategory(int id)
        {
            await _examService.DeleteCategoryAsync(id);
            return Json(new { success = true, message = "Category deleted successfully." });
        }

        [HttpPost]
        public async Task<IActionResult> createexamtype(string typename)
        {
            if (string.IsNullOrEmpty(typename))
            {
                return Json(new { success = false, message = "Please enter exam type name." });
            }

            await _examService.createexamtype(typename);
            return Json(new { success = true, message = "Exam Type added successfully." });
        }

        [HttpPost]
        public async Task<IActionResult> updateexamtype(int id, string name)
        {
            if (string.IsNullOrEmpty(name)) return Json(new { success = false, message = "Name cannot be empty." });
            await _examService.UpdateExamTypeAsync(id, name);
            return Json(new { success = true, message = "Exam Type updated successfully." });
        }

        [HttpPost]
        public async Task<IActionResult> deleteexamtype(int id)
        {
            try
            {
                await _examService.DeleteExamTypeAsync(id);
                return Json(new { success = true, message = "Exam Type deleted successfully." });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "Cannot delete Exam Type because it is in use by existing exams." });
            }
        }

        // --- ROLES & DYNAMIC PERMISSIONS MANAGEMENT ---
        public class ModulePermissionViewModel
        {
            public string ModuleKey { get; set; } = string.Empty;
            public string DisplayName { get; set; } = string.Empty;
            public string ControllerName { get; set; } = string.Empty;
            public string ActionName { get; set; } = string.Empty;
            public bool CanAccess { get; set; }
            public bool CanCreate { get; set; }
            public bool CanEdit { get; set; }
            public bool CanDelete { get; set; }
        }

        public class ModulePermissionInput
        {
            public string ModuleKey { get; set; } = string.Empty;
            public bool CanAccess { get; set; }
            public bool CanCreate { get; set; }
            public bool CanEdit { get; set; }
            public bool CanDelete { get; set; }
        }

        private static readonly List<(string Key, string Name, string Ctrl, string Act, string[] AddActs)> DashboardModules = new()
        {
            ("LMS_Overview", "LMS Overview (Examination Dash)", "Admin", "Index", new string[] { }),
            ("ChangeRequests", "Change Requests (CR)", "Admin", "ChangeRequests", new[] { "GetChangeRequestsList", "CreateChangeRequest", "GetChangeRequestDetails", "UpdateChangeRequestStatus", "UpdateChangeRequestPriority" }),
            ("AttendanceDash", "Attendance Dashboard", "Attendance", "Index", new string[] { }),
            ("ProgramDash", "Program Dashboard", "Materials", "Index", new string[] { }),
            ("Items", "Items Management", "Admin", "Items", new[] { "AddItem", "EditItem", "DeleteItem", "GetItemsPaged", "UpdateItemCustomDefinition", "SyncItems" }),
            ("WeeklyExams", "Weekly Exams Matrix", "Admin", "WeeklyExams", new[] { "GetWeeklyExamsForFilter", "GetGenerationRules", "GetExamsForFilter" }),
            ("WaveExams", "Wave Exams Matrix", "Admin", "WaveExams", new[] { "GetWaveExamsForFilter", "GetExamsForFilter" }),
            ("AllExams", "All Exams Matrix (Custom & Varieties)", "Admin", "Exams", new[] { "GetExamsForFilter", "ImportQuestionsFromExcel" }),
            ("Assignments", "Wave Assignments", "Admin", "Assignments", new[] { "GetEligibleUsersForExam", "AssignExamToStudents", "ReassignExamToStudents", "RemoveStudentFromExam", "RemoveAllStudentsFromExam", "WipeStudentData", "GetAssignmentsPaged", "GetAppCategories", "SearchItems", "SearchActiveIngredients", "GetActiveIngredientList", "SaveActiveIngredientList", "UpdateActiveIngredientOption", "DeleteActiveIngredientOption", "SearchProductForms", "GetProductFormList", "SaveProductFormList", "UpdateProductFormOption", "DeleteProductFormOption", "SearchManufacturers", "GetManufacturerList", "SaveManufacturerList", "UpdateManufacturerOption", "DeleteManufacturerOption", "SearchDescriptionKeywords", "SearchItemColumnValues", "GetAssignmentDetails", "GetAssignmentQuestions", "CreateAssignment", "UpdateAssignment", "DeleteAssignment", "GetAssignmentAttempts", "SaveAssignmentAttemptFeedback", "DeleteAssignmentAttempt", "ExportAssignmentAttemptsToExcel", "GetWaveAssignmentTopicOptions", "CreateTimedAccessLink", "GetTimedAccessLinks", "RevokeTimedAccessLink", "DeleteTimedAccessLink", "GetTimedLinkTargets", "DownloadExamQuestionsTemplate", "DownloadCertificatesTemplate", "GetAssignmentRoles", "GetDuplicateCodeUsers", "MergeDuplicateCodeUsers", "GetPasswordChangeRequests", "ReviewPasswordChangeRequest", "GetWaveAssignmentsMatrix", "ExportWaveAssignmentsMatrixExcel", "GetBranchLeaderboardAndAlerts", "GetAssignmentWeaknessAnalytics" }),
            ("WeeklyAnalytics", "Weekly Analytics", "Admin", "WeeklyResults", new[] { "GetWeeklyResultsPaged", "ExportAllStudentsToExcel", "SendFailEmails" }),
            ("WaveAnalytics", "Wave Analytics", "Admin", "WaveyResults", new string[] { }),
            ("GeneralAnalytics", "General Analytics", "Admin", "Students", new[] { "ExportStudentsToExcel", "GetStudentExamReview" }),
            ("LiveMonitor", "Live Monitor", "Admin", "LiveMonitor", new[] { "GetLiveMonitorData", "GetLiveMonitorPaged", "ExportLiveMonitorToExcel", "GetExamsByWaveId" }),
            ("Certificates", "Certificates Management", "Admin", "Certificates", new[] { "ExportWaveResultsToExcel", "UploadCertificatesOnlyExcel", "SendCertificates", "MoveUserToWave", "UploadCertificatesPdfs", "GetStudentWaveDetails", "DeleteCertificate" }),
            ("TraineeProfile", "Trainee 360° Profile", "Admin", "TraineeProfile", new[] { "GetTraineeDetailsByCode", "GetUnassignedUsersList", "ExportUnassignedUsersToExcel", "SearchTrainees", "GetTrainee360Data" }),
            ("NewCome", "New Come Requests (Pending)", "Admin", "PendingRequests", new[] { "ApproveRequest", "RejectRequest" }),
            ("PersonnelRegistry", "Personnel Registry (Main Access)", "Admin", "AllUsers", new[] { "GetUsersPaged", "AddUser", "DownloadPersonnelTemplate", "CheckExistence", "DownloadBranchUpdateTemplate", "ImportBranchUpdatesFromExcel", "DownloadShiftUpdateTemplate", "ImportShiftUpdatesFromExcel", "UpdateUserDepartment", "DownloadDepartmentUpdateTemplate", "ImportDepartmentUpdatesFromExcel" }),
            ("Personnel_EditProfile", "Personnel Action: Edit Profile & Branch", "Admin", "UpdateUserProfile", new string[] { }),
            ("Personnel_EditShift", "Personnel Action: Change Shift", "Admin", "UpdateUserShift", new string[] { }),
            ("Personnel_EditRole", "Personnel Action: Change Role / Classification", "Admin", "UpdateUserRole", new string[] { }),
            ("Personnel_ResetPassword", "Personnel Action: Reset Password", "Admin", "ResetUserPassword", new string[] { }),
            ("Personnel_SendMessage", "Personnel Action: Send Custom Message", "Admin", "SendCustomEmail", new string[] { }),
            ("Personnel_Delete", "Personnel Action: Delete / Deactivate User", "Admin", "DeleteUserPermanently", new[] { "DeactivateUser", "ActivateUser", "DeleteUser" }),
            ("Deactivated", "Deactivated Users", "Admin", "DeactivatedUsers", new[] { "DeactivateUser", "ActivateUser", "DeactivateUserByCode", "ImportDeactivationsFromExcel" }),
            ("BatchCycles", "Wave Cycles (Waves)", "Admin", "Waves", new[] { "WaveDetails", "GetWaves", "CreateWave", "EditWave", "GetWaveUserIds", "GetUsersByWaveId", "GetWaveCardDetails", "ExportWavePersonnelExcel", "AssignUsersToWave", "ImportUsersToWaveFromExcel", "DeleteWave" }),
            ("BatchCycles_RemoveUser", "Wave Action: Remove User from Wave", "Admin", "RemoveUserFromWave", new string[] { }),
            ("SmartWavePlanner", "Smart Wave Planner", "Admin", "SmartWaveProposal", new[] { "GenerateWaveCandidates", "ExportProposedCandidatesToExcel", "ConfirmWaveProposalEnrollment" }),
            ("NominationHistory", "Nomination History (Waves & Companies)", "Admin", "NominationHistory", new[] { "ExportNominationHistoryExcel" }),
            ("WaveQuizzes", "Wave Quizzes & Certification Scoring", "Admin", "Quizzes", new[] { "CreateQuiz", "UpdateQuiz", "DeleteQuiz", "ToggleQuizStatus", "GetQuizQuestions", "SaveQuizQuestions", "GetQuizAttempts", "GetTopicsByCategory", "GetWaveGradingSummary", "SaveWaveScoreWeights", "RunWaveCertificationAutomation" }),
            ("Companies", "Companies Management", "Admin", "Companies", new[] { "AddCompany", "EditCompany", "DeleteCompany", "ClearCompanyTrainees", "ImportCompanyTraineesFromExcel", "GetCompanyTrainees", "DeleteCompanyTrainee", "AddCompanyTraineeManually" }),
            ("Branches", "Branches Management", "Admin", "Branches", new[] { "AddBranch", "EditBranch", "DeleteBranch", "DownloadBranchesTemplate", "ImportBranchesFromExcel", "MergeBranch" }),
            ("BranchSupervisors", "Branch Supervisors Management", "Admin", "BranchSupervisors", new[] { "AddBranchSupervisor", "DeleteBranchSupervisor", "GetSupervisorBranches", "SaveSupervisorBranches", "DeleteSupervisorBranches" }),
            ("WorkShifts", "Work Shifts Management", "Admin", "Shifts", new[] { "AddShift", "EditShift", "DeleteShift", "GetShiftDetails", "DownloadShiftsTemplate", "ImportShiftsFromExcel", "GetDuplicateTimeShifts", "MergeShifts" }),
            ("Departments", "Departments Management", "Admin", "Departments", new[] { "SaveDepartment", "DeleteDepartment", "DownloadDepartmentUpdateTemplate", "ImportDepartmentUpdatesFromExcel", "GetDepartmentPersonnel", "ExportDepartmentPersonnelToExcel" }),
            ("AttendanceTrends", "Attendance Trends", "Attendance", "Analytics", new string[] { }),
            ("SkillTracks", "Skill Tracks", "SkillTracks", "Index", new string[] { }),
            ("SystemRoles", "System Roles Configuration", "Admin", "Roles", new[] { "CreateRole", "DeleteRole" }),
            ("RolePermissions", "Role Permissions Console", "Admin", "Permissions", new[] { "SavePermissions", "GetPermissionsForRole" }),
            ("QuestionCategories", "Question Categories", "Admin", "getallcategories", new[] { "AddCategory", "EditCategory", "DeleteCategory" }),
            ("ExamVarieties", "Exam Varieties", "Admin", "getallexamtypes", new[] { "AddExamType", "EditExamType", "DeleteExamType" }),
            ("CourseStructure", "Course Structure", "Admin", "Structure", new[] { "AddCourse", "EditCourse", "DeleteCourse" }),
            ("ExamInstructions", "Exam Instructions", "Admin", "ManageInstructions", new[] { "SaveInstruction", "DeleteInstruction" }),
            ("ManageHome", "Homepage CMS Management", "Admin", "ManageHome", new[] { "UploadSliderImage", "DeleteSliderImage", "ToggleSliderImage", "SaveHomeSection", "DeleteHomeSection", "ToggleHomeSection", "SaveFacultyMember", "DeleteFacultyMember", "ToggleFacultyMember" })
        };

        private static string HumanizeActionName(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (i > 0 && char.IsUpper(c) && !char.IsUpper(input[i - 1]))
                {
                    sb.Append(' ');
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private List<ModulePermissionViewModel> BuildFullPermissionsList(List<RolePermission> currentPermissions)
        {
            var model = new List<ModulePermissionViewModel>();
            var coveredActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Pre-Configured System Modules
            foreach (var module in DashboardModules)
            {
                coveredActions.Add($"{module.Ctrl}:{module.Act}");
                if (module.AddActs != null)
                {
                    foreach (var addAct in module.AddActs)
                    {
                        coveredActions.Add($"{module.Ctrl}:{addAct}");
                    }
                }

                var perm = currentPermissions.FirstOrDefault(p => 
                    p.ControllerName.Equals(module.Ctrl, StringComparison.OrdinalIgnoreCase) && 
                    p.ActionName.Equals(module.Act, StringComparison.OrdinalIgnoreCase));

                model.Add(new ModulePermissionViewModel
                {
                    ModuleKey = module.Key,
                    DisplayName = module.Name,
                    ControllerName = module.Ctrl,
                    ActionName = module.Act,
                    CanAccess = perm?.CanAccess ?? false,
                    CanCreate = perm?.CanCreate ?? false,
                    CanEdit = perm?.CanEdit ?? false,
                    CanDelete = perm?.CanDelete ?? false
                });
            }

            // 2. Reflection Auto-Discovery for any new standalone Page Actions
            try
            {
                var assembly = typeof(AdminController).Assembly;
                var controllerTypes = assembly.GetTypes()
                    .Where(t => typeof(Microsoft.AspNetCore.Mvc.Controller).IsAssignableFrom(t) && !t.IsAbstract)
                    .ToList();

                foreach (var ctrlType in controllerTypes)
                {
                    string ctrlName = ctrlType.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase)
                        ? ctrlType.Name.Substring(0, ctrlType.Name.Length - 10)
                        : ctrlType.Name;

                    var methods = ctrlType.GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly)
                        .Where(m => typeof(Microsoft.AspNetCore.Mvc.IActionResult).IsAssignableFrom(m.ReturnType) || 
                                    (m.ReturnType.IsGenericType && m.ReturnType.GetGenericTypeDefinition() == typeof(Task<>) && typeof(Microsoft.AspNetCore.Mvc.IActionResult).IsAssignableFrom(m.ReturnType.GetGenericArguments()[0])))
                        .ToList();

                    foreach (var method in methods)
                    {
                        string actName = method.Name;
                        if (coveredActions.Contains($"{ctrlName}:{actName}")) continue;

                        // Skip internal backend API / AJAX / Utility handlers that don't represent independent pages
                        if (actName.StartsWith("Get") || actName.StartsWith("Fetch") || actName.StartsWith("Build") ||
                            actName.StartsWith("Save") || actName.StartsWith("Delete") || actName.StartsWith("Toggle") ||
                            actName.StartsWith("Upload") || actName.StartsWith("Export") || actName.StartsWith("Download") ||
                            actName.StartsWith("Check") || actName.StartsWith("Update") || actName.StartsWith("Sync") ||
                            actName.StartsWith("Reset") || actName.StartsWith("Assign") || actName.StartsWith("Remove") ||
                            actName.StartsWith("Wipe") || actName.StartsWith("Approve") || actName.StartsWith("Reject") ||
                            actName.StartsWith("Import") || actName.StartsWith("Move") || actName.StartsWith("Send"))
                        {
                            continue;
                        }

                        coveredActions.Add($"{ctrlName}:{actName}");

                        var perm = currentPermissions.FirstOrDefault(p => 
                            p.ControllerName.Equals(ctrlName, StringComparison.OrdinalIgnoreCase) && 
                            p.ActionName.Equals(actName, StringComparison.OrdinalIgnoreCase));

                        string autoKey = $"Auto_{ctrlName}_{actName}";
                        string humanName = HumanizeActionName(actName);
                        model.Add(new ModulePermissionViewModel
                        {
                            ModuleKey = autoKey,
                            DisplayName = $"{ctrlName}: {humanName}",
                            ControllerName = ctrlName,
                            ActionName = actName,
                            CanAccess = perm?.CanAccess ?? false,
                            CanCreate = perm?.CanCreate ?? false,
                            CanEdit = perm?.CanEdit ?? false,
                            CanDelete = perm?.CanDelete ?? false
                        });
                    }
                }
            }
            catch { }

            return model;
        }

        [HttpGet]
        public async Task<IActionResult> Permissions(string roleName)
        {
            var roles = await _roleManager.Roles.Where(r => r.Name != "Admin").Select(r => r.Name).ToListAsync();
            
            if (string.IsNullOrEmpty(roleName) && roles.Any())
            {
                roleName = roles.First();
            }

            ViewBag.Roles = roles;
            ViewBag.SelectedRole = roleName;

            var currentPermissions = string.IsNullOrEmpty(roleName)
                ? new List<RolePermission>()
                : (await _examService.GetPermissionsForRoleAsync(roleName)).ToList();

            var model = BuildFullPermissionsList(currentPermissions);
            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> SavePermissions(string roleName, [FromBody] List<ModulePermissionInput> permissions)
        {
            if (string.IsNullOrEmpty(roleName))
            {
                return Json(new { success = false, message = "Role name is required." });
            }

            var dbPermissions = new List<RolePermission>();
            var addedPairs = new HashSet<(string Controller, string Action)>();

            foreach (var input in permissions)
            {
                string ctrlName = "";
                string actName = "";
                string[] addActs = null;

                var module = DashboardModules.FirstOrDefault(m => m.Key == input.ModuleKey);
                if (module.Key != null)
                {
                    ctrlName = module.Ctrl;
                    actName = module.Act;
                    addActs = module.AddActs;
                }
                else if (input.ModuleKey != null && input.ModuleKey.StartsWith("Auto_"))
                {
                    var parts = input.ModuleKey.Split('_', 3);
                    if (parts.Length == 3)
                    {
                        ctrlName = parts[1];
                        actName = parts[2];
                    }
                }

                if (string.IsNullOrEmpty(ctrlName) || string.IsNullOrEmpty(actName)) continue;

                var ctrlLower = ctrlName.ToLowerInvariant();
                var actLower = actName.ToLowerInvariant();

                if (addedPairs.Add((ctrlLower, actLower)))
                {
                    dbPermissions.Add(new RolePermission
                    {
                        RoleName = roleName,
                        ControllerName = ctrlName,
                        ActionName = actName,
                        CanAccess = input.CanAccess,
                        CanCreate = input.CanCreate,
                        CanEdit = input.CanEdit,
                        CanDelete = input.CanDelete
                    });
                }

                if (addActs != null)
                {
                    foreach (var act in addActs)
                    {
                        var addActLower = act.ToLowerInvariant();
                        if (addedPairs.Add((ctrlLower, addActLower)))
                        {
                            dbPermissions.Add(new RolePermission
                            {
                                RoleName = roleName,
                                ControllerName = ctrlName,
                                ActionName = act,
                                CanAccess = input.CanAccess,
                                CanCreate = input.CanCreate,
                                CanEdit = input.CanEdit,
                                CanDelete = input.CanDelete
                            });
                        }
                    }
                }
            }

            try
            {
                await _examService.SavePermissionsForRoleAsync(roleName, dbPermissions);
                return Json(new { success = true, message = $"Permissions for role '{roleName}' updated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error saving permissions: {ex.Message}" });
            }
        }

        [HttpGet]
        public IActionResult Roles()
        {
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetRolesList()
        {
            var roles = await _roleManager.Roles.Select(r => new { r.Id, r.Name }).ToListAsync();
            return Json(roles);
        }

        [HttpPost]
        public async Task<IActionResult> AddRole(string roleName)
        {
            if (string.IsNullOrWhiteSpace(roleName)) return Json(new { success = false, message = "Role name cannot be empty." });
            if (await _roleManager.RoleExistsAsync(roleName)) return Json(new { success = false, message = "Role already exists." });
            var result = await _roleManager.CreateAsync(new IdentityRole(roleName));
            return Json(new { success = result.Succeeded, message = result.Succeeded ? "Role added." : "Error adding role." });
        }

        [HttpPost]
        public async Task<IActionResult> UpdateRole(string roleId, string newRoleName)
        {
            if (string.IsNullOrWhiteSpace(newRoleName)) return Json(new { success = false, message = "Role name cannot be empty." });
            var role = await _roleManager.FindByIdAsync(roleId);
            if (role == null) return Json(new { success = false, message = "Role not found." });
            if (await _roleManager.RoleExistsAsync(newRoleName) && role.Name != newRoleName) return Json(new { success = false, message = "Role name already in use." });
            
            role.Name = newRoleName;
            var result = await _roleManager.UpdateAsync(role);
            return Json(new { success = result.Succeeded, message = result.Succeeded ? "Role updated." : "Error updating role." });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteRole(string roleId)
        {
            var role = await _roleManager.FindByIdAsync(roleId);
            if (role == null) return Json(new { success = false, message = "Role not found." });
            
            var usersInRole = await _userManager.GetUsersInRoleAsync(role.Name);
            if (usersInRole.Any()) return Json(new { success = false, message = "Cannot delete role because it is assigned to users." });

            var result = await _roleManager.DeleteAsync(role);
            return Json(new { success = result.Succeeded, message = result.Succeeded ? "Role deleted." : "Error deleting role." });
        }

        [HttpGet]
        public async Task<IActionResult> ManageInstructions()
        {
            var instructions = await _examService.GetInstructionsAsync();
            return View("ManageInstructions", instructions);
        }

        [HttpPost]
        public async Task<IActionResult> UpdateInstructions(string instructions)
        {
            await _examService.UpdateInstructionsAsync(instructions);
            TempData["SuccessMessage"] = "Instructions updated successfully.";
            return RedirectToAction("ManageInstructions");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUserProfile(string userId, string email, string userName, string userCode)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(email))
                return Json(new { success = false, message = "User and email are required." });

            var user = await _userManager.FindByIdAsync(userId);
            if (user == null)
                return Json(new { success = false, message = "User not found." });

            var cleanFullName = (userName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(cleanFullName))
                return Json(new { success = false, message = "User name is required." });

            var normalizedName = cleanFullName.Replace(" ", "_");

            var existingEmail = await _userManager.FindByEmailAsync(email.Trim());
            if (existingEmail != null && existingEmail.Id != userId)
                return Json(new { success = false, message = "This email is already assigned to another account." });

            var existingByName = await _userManager.FindByNameAsync(normalizedName);
            if (existingByName != null && existingByName.Id != userId)
                return Json(new { success = false, message = "This user name is already in use." });

            user.FullName = cleanFullName;
            user.UserCode = string.IsNullOrWhiteSpace(userCode) ? null : userCode.Trim();

            // Only touch BranchId when the client sends branchId (changed branch or explicit clear).
            // Omitting the field preserves the current branch (fixes empty <select> sending "" and wiping BranchId).
            if (Request.HasFormContentType && Request.Form.ContainsKey("branchId"))
            {
                var rawBr = Request.Form["branchId"].ToString();
                if (string.IsNullOrWhiteSpace(rawBr))
                    user.BranchId = null;
                else if (int.TryParse(rawBr, out var bid))
                    user.BranchId = bid;
            }

            if (Request.HasFormContentType && Request.Form.ContainsKey("departmentId"))
            {
                var rawDept = Request.Form["departmentId"].ToString();
                if (string.IsNullOrWhiteSpace(rawDept))
                    user.DepartmentId = null;
                else if (int.TryParse(rawDept, out var did))
                    user.DepartmentId = (did > 0 ? did : null);
            }

            var setName = await _userManager.SetUserNameAsync(user, normalizedName);
            if (!setName.Succeeded)
                return Json(new { success = false, message = string.Join("; ", setName.Errors.Select(e => e.Description)) });

            var setEmail = await _userManager.SetEmailAsync(user, email.Trim());
            if (!setEmail.Succeeded)
                return Json(new { success = false, message = string.Join("; ", setEmail.Errors.Select(e => e.Description)) });

            user.UpdatedAt = DateTime.Now;
            user.UpdatedBy = User.Identity?.Name ?? "Admin";

            var update = await _userManager.UpdateAsync(user);
            if (!update.Succeeded)
                return Json(new { success = false, message = string.Join("; ", update.Errors.Select(e => e.Description)) });

            // Direct SQL update to guarantee FullName and audit trail are persisted in AspNetUsers
            using (var directConn = new SqlConnection(_connectionString))
            {
                await directConn.ExecuteAsync(@"
                    UPDATE dbo.AspNetUsers 
                    SET FullName = @FullName, 
                        UserCode = @UserCode, 
                        BranchId = @BranchId, 
                        DepartmentId = @DepartmentId,
                        UpdatedAt = @UpdatedAt, 
                        UpdatedBy = @UpdatedBy 
                    WHERE Id = @UserId", 
                    new { 
                        FullName = cleanFullName, 
                        UserCode = user.UserCode, 
                        BranchId = user.BranchId, 
                        DepartmentId = user.DepartmentId,
                        UpdatedAt = user.UpdatedAt, 
                        UpdatedBy = user.UpdatedBy, 
                        UserId = user.Id 
                    });
            }

            var branchLabel = "GLOBAL";
            if (user.BranchId.HasValue)
            {
                var branches = await _examService.GetAllBranchesAsync();
                var match = branches.FirstOrDefault(b => int.TryParse(b.Id, out var bid) && bid == user.BranchId.Value);
                if (match != null && !string.IsNullOrWhiteSpace(match.BranchName))
                    branchLabel = match.BranchName;
            }
            return Json(new
            {
                success = true,
                message = "Profile updated.",
                email = user.Email,
                userName = user.FullName ?? user.UserName,
                userCode = user.UserCode,
                branchId = user.BranchId,
                branchName = branchLabel,
                departmentId = user.DepartmentId
            });
        }

        [HttpPost]
        public async Task<IActionResult> SendCustomEmail(string userId, string subject, string message)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(message))
                return Json(new { success = false, message = "User and message are required." });

            try
            {
                var user = await _userManager.FindByIdAsync(userId);
                if (user == null) return Json(new { success = false, message = "User not found." });

                var body = $@"
                    <div style='font-family: sans-serif; max-width: 600px; margin: 0 auto; padding: 25px; border: 1px solid #e2e8f0; border-radius: 16px; color: #1e293b;'>
                        <div style='text-align: center; margin-bottom: 25px;'>
                            <h2 style='color: #4f46e5; margin: 0;'>Eltarshoubi Academy</h2>
                            <div style='width: 50px; height: 3px; background: #4f46e5; margin: 10px auto;'></div>
                        </div>
                        <p style='font-size: 16px; line-height: 1.6;'>Hello <b>{user.UserName}</b>,</p>
                        <div style='background: #f8fafc; padding: 20px; border-radius: 12px; margin: 20px 0; border-left: 4px solid #4f46e5;'>
                            <p style='margin: 0; white-space: pre-wrap;'>{message}</p>
                        </div>
                        <p style='font-size: 14px; color: #64748b;'>If you have any questions, please contact the administration.</p>
                        <hr style='border: none; border-top: 1px solid #f1f5f9; margin: 25px 0;' />
                        <p style='font-size: 11px; color: #94a3b8; text-align: center;'>Eltarshoubi Academy - Online Examination System</p>
                    </div>";

                try 
                {
                    await _emailSender.SendEmailAsync(user.Email, subject ?? "Important Message from Academy", body);
                    return Json(new { success = true, message = "Email sent successfully to " + user.Email });
                }
                catch (Exception ex) when (ex.Message.Contains("LIMIT_REACHED"))
                {
                    return Json(new { success = false, message = ex.Message.Replace("LIMIT_REACHED: ", "") });
                }
                catch (Exception ex)
                {
                    return Json(new { success = false, message = "Email failed to send: " + ex.Message });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Failed to send email: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ResetUserPassword(string userId, string newPassword)
        {
            if (string.IsNullOrEmpty(userId)) return Json(new { success = false, message = "User ID required." });
            if (string.IsNullOrEmpty(newPassword)) newPassword = "TempPass@123";

            try
            {
                var user = await _userManager.FindByIdAsync(userId);
                if (user == null) return Json(new { success = false, message = "User not found." });

                var hasPassword = await _userManager.HasPasswordAsync(user);
                if (hasPassword)
                {
                    var removeResult = await _userManager.RemovePasswordAsync(user);
                    if (!removeResult.Succeeded)
                    {
                        return Json(new { success = false, message = "Failed to remove old password: " + string.Join(", ", removeResult.Errors.Select(e => e.Description)) });
                    }
                }

                var result = await _userManager.AddPasswordAsync(user, newPassword);
                if (result.Succeeded)
                {
                    try
                    {
                        using var conn = new SqlConnection(_connectionString);
                        await conn.ExecuteAsync(@"
                            IF EXISTS (SELECT 1 FROM UserSavedPasswords WHERE UserId = @UserId)
                            BEGIN
                                UPDATE UserSavedPasswords 
                                SET PlainPassword = @PlainPassword, UpdatedAt = GETDATE(), UpdatedBy = 'Admin' 
                                WHERE UserId = @UserId;
                            END
                            ELSE
                            BEGIN
                                INSERT INTO UserSavedPasswords (UserId, PlainPassword, UpdatedAt, UpdatedBy) 
                                VALUES (@UserId, @PlainPassword, GETDATE(), 'Admin');
                            END;

                            UPDATE AspNetUsers 
                            SET UpdatedAt = GETDATE(), UpdatedBy = @AdminName 
                            WHERE Id = @UserId;", new { UserId = userId, PlainPassword = newPassword, AdminName = User.Identity?.Name ?? "Admin" });
                    }
                    catch { }

                    return Json(new { success = true, message = $"Password has been successfully updated to '{newPassword}'." });
                }

                return Json(new { success = false, message = string.Join(", ", result.Errors.Select(e => e.Description)) });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetUserSavedPassword(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return Json(new { success = false, message = "User ID required." });

            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            var currentLoggedInUser = User.Identity?.Name;
            bool isAdmin = User.IsInRole("Admin");
            bool canResetPassword = isAdmin || (currentLoggedInUser != null && await _examService.HasPermissionAsync(userRoles, "Admin", "ResetUserPassword"));

            if (!canResetPassword)
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var saved = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT P.PlainPassword, P.UpdatedAt, P.UpdatedBy, U.UserName, U.Email 
                    FROM UserSavedPasswords P
                    INNER JOIN AspNetUsers U ON P.UserId = U.Id
                    WHERE P.UserId = @UserId", new { UserId = userId });

                if (saved == null || string.IsNullOrEmpty((string)saved.PlainPassword))
                {
                    return Json(new { success = false, message = "لا يوجد كلمة سر محفوظة لهذا المستخدم (لم يتم إعادة تعيينها من قبل)." });
                }

                return Json(new { 
                    success = true, 
                    password = (string)saved.PlainPassword, 
                    updatedAt = ((DateTime)saved.UpdatedAt).ToString("yyyy-MM-dd HH:mm"),
                    updatedBy = (string)saved.UpdatedBy,
                    userName = (string)saved.UserName
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ResendAssignmentEmail(int examId, string userId)
        {
            if (string.IsNullOrEmpty(userId) || examId <= 0)
                return Json(new { success = false, message = "Invalid parameters." });

            try
            {
                var siteUrl = "http://41.33.149.186:5208";
                // Offload to background task so UI returns immediately
                _ = Task.Run(async () => {
                    try { await _examService.SendExamAssignmentEmailAsync(userId, examId, siteUrl); }
                    catch { /* Log failure if needed */ }
                });

                return Json(new { success = true, message = "Email sending initiated." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Failed: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUser(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Json(new { success = false, message = "User ID is required." });

            var currentId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (string.Equals(userId, currentId, StringComparison.Ordinal))
                return Json(new { success = false, message = "You cannot delete your own account." });

            try
            {
                await _examService.DeleteUserCascadeAsync(userId);
                return Json(new { success = true, message = "User and related records were removed." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        public class MergeDuplicateCodeUsersDto
        {
            public string UserCode { get; set; } = "";
            public string KeepUserId { get; set; } = "";
            public string KeepRole { get; set; } = "";
        }

        [HttpGet("Admin/GetDuplicateCodeUsers")]
        public async Task<IActionResult> GetDuplicateCodeUsers()
        {
            using var conn = new SqlConnection(_connectionString);
            var rows = (await conn.QueryAsync<dynamic>(@"
                WITH DupCodes AS (
                    SELECT LTRIM(RTRIM(U.UserCode)) AS CleanCode
                    FROM dbo.AspNetUsers U WITH (NOLOCK)
                    LEFT JOIN dbo.AspNetUserRoles UR WITH (NOLOCK) ON U.Id = UR.UserId
                    WHERE U.UserCode IS NOT NULL AND LTRIM(RTRIM(U.UserCode)) <> ''
                    GROUP BY LTRIM(RTRIM(U.UserCode))
                    HAVING COUNT(DISTINCT U.Id) > 1 OR COUNT(DISTINCT UR.RoleId) > 1
                )
                SELECT U.Id AS UserId,
                       ISNULL(U.FullName, U.UserName) AS FullName,
                       ISNULL(U.Email, N'') AS Email,
                       LTRIM(RTRIM(U.UserCode)) AS UserCode,
                       ISNULL(B.BranchName, N'-') AS BranchName,
                       ISNULL(U.IsDeactivated, 0) AS IsDeactivated,
                       R.Name AS RoleName
                FROM dbo.AspNetUsers U WITH (NOLOCK)
                INNER JOIN DupCodes DC ON LTRIM(RTRIM(U.UserCode)) = DC.CleanCode
                LEFT JOIN dbo.Branches B WITH (NOLOCK) ON U.BranchId = B.Id
                LEFT JOIN dbo.AspNetUserRoles UR WITH (NOLOCK) ON U.Id = UR.UserId
                LEFT JOIN dbo.AspNetRoles R WITH (NOLOCK) ON UR.RoleId = R.Id
                ORDER BY LTRIM(RTRIM(U.UserCode)) ASC, U.Id ASC")).ToList();

            var groups = rows
                .GroupBy(r => (string)r.UserCode, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var accounts = g.GroupBy(x => (string)x.UserId).Select(ag =>
                    {
                        var first = ag.First();
                        var roles = ag.Select(x => (string?)x.RoleName).Where(rn => !string.IsNullOrWhiteSpace(rn)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        return new
                        {
                            userId = (string)first.UserId,
                            fullName = (string)first.FullName,
                            email = (string)first.Email,
                            branchName = (string)first.BranchName,
                            isDeactivated = Convert.ToBoolean(first.IsDeactivated),
                            roles
                        };
                    }).ToList();

                    var distinctRoles = accounts.SelectMany(a => a.roles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    return new
                    {
                        userCode = g.Key,
                        fullName = accounts.FirstOrDefault()?.fullName ?? "",
                        accountCount = accounts.Count,
                        roleCount = distinctRoles.Count,
                        distinctRoles,
                        accounts
                    };
                })
                .ToList();

            return Json(new { success = true, groups });
        }

        [HttpPost("Admin/MergeDuplicateCodeUsers")]
        public async Task<IActionResult> MergeDuplicateCodeUsers([FromBody] MergeDuplicateCodeUsersDto req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.UserCode) || string.IsNullOrWhiteSpace(req.KeepUserId) || string.IsNullOrWhiteSpace(req.KeepRole))
                return Json(new { success = false, message = "يرجى تحديد الكود والحساب والرول المطلوب الإبقاء عليه." });

            string cleanCode = req.UserCode.Trim();
            string keepUserId = req.KeepUserId.Trim();
            string keepRole = req.KeepRole.Trim();

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var allUsersWithCode = (await conn.QueryAsync<string>(@"
                SELECT Id FROM dbo.AspNetUsers WITH (NOLOCK)
                WHERE LTRIM(RTRIM(UserCode)) = @Code", new { Code = cleanCode })).ToList();

            if (!allUsersWithCode.Contains(keepUserId))
                return Json(new { success = false, message = "الحساب المختار غير موجود لهذا الكود." });

            var roleId = await conn.QueryFirstOrDefaultAsync<string>(
                "SELECT Id FROM dbo.AspNetRoles WITH (NOLOCK) WHERE Name = @RoleName",
                new { RoleName = keepRole });

            if (string.IsNullOrEmpty(roleId))
                return Json(new { success = false, message = "الرول المختار غير موجود." });

            var dupUserIds = allUsersWithCode.Where(id => !string.Equals(id, keepUserId, StringComparison.Ordinal)).ToList();

            foreach (var dupId in dupUserIds)
            {
                // Move UserWaves without violating duplicates
                await conn.ExecuteAsync(@"
                    IF OBJECT_ID('dbo.UserWaves', 'U') IS NOT NULL
                    BEGIN
                        UPDATE uw SET UserId = @KeepId
                        FROM dbo.UserWaves uw
                        WHERE uw.UserId = @DupId
                          AND NOT EXISTS (SELECT 1 FROM dbo.UserWaves k WHERE k.UserId = @KeepId AND k.WaveId = uw.WaveId);
                    END", new { KeepId = keepUserId, DupId = dupId });

                // Move exam attempts, assignment attempts, certificates, notifications
                await conn.ExecuteAsync(@"
                    IF OBJECT_ID('dbo.UserExamAttempts', 'U') IS NOT NULL
                        UPDATE dbo.UserExamAttempts SET UserId = @KeepId WHERE UserId = @DupId;
                    IF OBJECT_ID('dbo.StudentAssignmentAttempts', 'U') IS NOT NULL
                        UPDATE dbo.StudentAssignmentAttempts SET UserId = @KeepId WHERE UserId = @DupId;
                    IF OBJECT_ID('dbo.Certificates', 'U') IS NOT NULL
                        UPDATE dbo.Certificates SET UserId = @KeepId WHERE UserId = @DupId;
                    IF OBJECT_ID('dbo.Notifications', 'U') IS NOT NULL
                        UPDATE dbo.Notifications SET UserId = @KeepId WHERE UserId = @DupId;",
                    new { KeepId = keepUserId, DupId = dupId });

                await _examService.DeleteUserCascadeAsync(dupId);
            }

            // Ensure keepUserId has ONLY the chosen role
            await conn.ExecuteAsync("DELETE FROM dbo.AspNetUserRoles WHERE UserId = @KeepId", new { KeepId = keepUserId });
            await conn.ExecuteAsync("INSERT INTO dbo.AspNetUserRoles (UserId, RoleId) VALUES (@KeepId, @RoleId)", new { KeepId = keepUserId, RoleId = roleId });

            return Json(new
            {
                success = true,
                message = $"تم دمج الكود ({cleanCode}) في سجل واحد بنجاح والإبقاء على رول ({keepRole})."
            });
        }

        public class ReviewPasswordChangeDto
        {
            public int Id { get; set; }
            public string Action { get; set; } = ""; // "approve" or "reject"
            public string? Note { get; set; }
        }

        private static async Task EnsurePasswordChangeRequestsTableAdminAsync(SqlConnection conn)
        {
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.PasswordChangeRequests', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.PasswordChangeRequests (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        UserId NVARCHAR(450) NOT NULL,
                        UserCode NVARCHAR(100) NULL,
                        FullName NVARCHAR(250) NULL,
                        Email NVARCHAR(256) NULL,
                        NewPasswordHash NVARCHAR(MAX) NOT NULL,
                        NewPlainPassword NVARCHAR(256) NULL,
                        Status NVARCHAR(30) NOT NULL DEFAULT 'Pending',
                        RequestedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
                        ReviewedAt DATETIME2 NULL,
                        ReviewedBy NVARCHAR(256) NULL,
                        ReviewNote NVARCHAR(500) NULL
                    );
                END");
        }

        [HttpGet("Admin/GetPasswordChangeRequests")]
        public async Task<IActionResult> GetPasswordChangeRequests()
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsurePasswordChangeRequestsTableAdminAsync(conn);

            var rows = (await conn.QueryAsync<dynamic>(@"
                SELECT TOP 100 r.Id, r.UserId, r.UserCode, r.FullName, r.Email, r.Status,
                       r.RequestedAt, r.ReviewedAt, r.ReviewedBy, r.ReviewNote,
                       ISNULL(b.BranchName, N'-') AS BranchName
                FROM dbo.PasswordChangeRequests r WITH (NOLOCK)
                LEFT JOIN dbo.AspNetUsers u WITH (NOLOCK) ON r.UserId = u.Id
                LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                ORDER BY CASE WHEN r.Status = 'Pending' THEN 0 ELSE 1 END, r.Id DESC")).ToList();

            var list = rows.Select(x => new
            {
                id = (int)x.Id,
                userId = (string)x.UserId,
                userCode = (string)(x.UserCode ?? ""),
                fullName = (string)(x.FullName ?? ""),
                email = (string)(x.Email ?? ""),
                branchName = (string)(x.BranchName ?? "-"),
                status = (string)(x.Status ?? "Pending"),
                requestedAt = x.RequestedAt != null ? ((DateTime)x.RequestedAt).ToString("yyyy-MM-dd HH:mm") : "",
                reviewedAt = x.ReviewedAt != null ? ((DateTime)x.ReviewedAt).ToString("yyyy-MM-dd HH:mm") : "",
                reviewedBy = (string)(x.ReviewedBy ?? ""),
                reviewNote = (string)(x.ReviewNote ?? "")
            }).ToList();

            int pendingCount = list.Count(x => string.Equals(x.status, "Pending", StringComparison.OrdinalIgnoreCase));
            return Json(new { success = true, pendingCount, requests = list });
        }

        [HttpPost("Admin/ReviewPasswordChangeRequest")]
        public async Task<IActionResult> ReviewPasswordChangeRequest([FromBody] ReviewPasswordChangeDto req)
        {
            if (req == null || req.Id <= 0 || string.IsNullOrWhiteSpace(req.Action))
                return Json(new { success = false, message = "طلب غير صالح." });

            using var conn = new SqlConnection(_connectionString);
            await EnsurePasswordChangeRequestsTableAdminAsync(conn);

            var item = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT TOP 1 * FROM dbo.PasswordChangeRequests WHERE Id = @Id",
                new { Id = req.Id });

            if (item == null)
                return Json(new { success = false, message = "الطلب غير موجود." });

            if (!string.Equals((string)item.Status, "Pending", StringComparison.OrdinalIgnoreCase))
                return Json(new { success = false, message = "تمت مراجعة هذا الطلب مسبقاً." });

            string adminName = User?.Identity?.Name ?? "Admin";
            bool isApprove = string.Equals(req.Action.Trim(), "approve", StringComparison.OrdinalIgnoreCase);

            if (isApprove)
            {
                string userId = (string)item.UserId;
                string newHash = (string)item.NewPasswordHash;
                string? plain = item.NewPlainPassword as string;

                await conn.ExecuteAsync(@"
                    UPDATE dbo.AspNetUsers
                    SET PasswordHash = @Hash,
                        SecurityStamp = NEWID()
                    WHERE Id = @UserId",
                    new { Hash = newHash, UserId = userId });

                if (!string.IsNullOrEmpty(plain))
                {
                    await conn.ExecuteAsync(@"
                        IF OBJECT_ID('dbo.UserSavedPasswords', 'U') IS NOT NULL
                        BEGIN
                            IF EXISTS (SELECT 1 FROM dbo.UserSavedPasswords WHERE UserId = @UserId)
                                UPDATE dbo.UserSavedPasswords SET PlainPassword = @Plain, UpdatedAt = GETDATE(), UpdatedBy = @By WHERE UserId = @UserId;
                            ELSE
                                INSERT INTO dbo.UserSavedPasswords (UserId, PlainPassword, UpdatedAt, UpdatedBy) VALUES (@UserId, @Plain, GETDATE(), @By);
                        END", new { UserId = userId, Plain = plain, By = adminName });
                }

                await conn.ExecuteAsync(@"
                    UPDATE dbo.PasswordChangeRequests
                    SET Status = 'Approved', ReviewedAt = GETDATE(), ReviewedBy = @By, ReviewNote = @Note
                    WHERE Id = @Id",
                    new { Id = req.Id, By = adminName, Note = req.Note ?? "Approved" });

                try
                {
                    await conn.ExecuteAsync(@"
                        IF OBJECT_ID('dbo.Notifications', 'U') IS NOT NULL
                            INSERT INTO dbo.Notifications (UserId, Title, Message, Type, LinkUrl, IsRead, CreatedAt)
                            VALUES (@UserId, N'تم اعتماد تغيير كلمة المرور', N'تمت موافقة الإدارة على طلب تغيير كلمة المرور الخاصة بك.', 'PasswordChange', '/Home/Profile', 0, GETDATE());",
                        new { UserId = userId });
                }
                catch { }

                return Json(new { success = true, message = "تم اعتماد وتفعيل كلمة المرور الجديدة بنجاح." });
            }
            else
            {
                string userId = (string)item.UserId;
                await conn.ExecuteAsync(@"
                    UPDATE dbo.PasswordChangeRequests
                    SET Status = 'Rejected', ReviewedAt = GETDATE(), ReviewedBy = @By, ReviewNote = @Note
                    WHERE Id = @Id",
                    new { Id = req.Id, By = adminName, Note = req.Note ?? "Rejected" });

                try
                {
                    await conn.ExecuteAsync(@"
                        IF OBJECT_ID('dbo.Notifications', 'U') IS NOT NULL
                            INSERT INTO dbo.Notifications (UserId, Title, Message, Type, LinkUrl, IsRead, CreatedAt)
                            VALUES (@UserId, N'تم رفض طلب تغيير كلمة المرور', N'تم رفض طلب تغيير كلمة المرور الخاصة بك من قبل الإدارة.', 'PasswordChange', '/Home/Profile', 0, GETDATE());",
                        new { UserId = userId });
                }
                catch { }

                return Json(new { success = true, message = "تم رفض طلب تغيير كلمة المرور." });
            }
        }

        [HttpGet("Admin/DownloadExamQuestionsTemplate")]
        public async Task<IActionResult> DownloadExamQuestionsTemplate(int examId = 0)
        {
            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Questions");

            var headers = new[]
            {
                "QuestionText", "CategoryId", "Points", "Difficulty",
                "Choice1", "IsCorrect1", "Choice2", "IsCorrect2",
                "Choice3", "IsCorrect3", "Choice4", "IsCorrect4",
                "TopicId"
            };

            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(1, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F766E");
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            var allCategories = (await _examService.GetAllCategoriesAsync()).ToList();
            int? examTypeId = null;
            if (examId > 0)
            {
                var exam = await _examService.GetExamByIdAsync(examId);
                examTypeId = exam?.ExamTypeId;
            }

            var filteredCategories = examTypeId.HasValue
                ? allCategories.Where(c => c.ExamTypeId == examTypeId.Value).ToList()
                : allCategories;
            int sampleCatId = filteredCategories.FirstOrDefault()?.Id ?? allCategories.FirstOrDefault()?.Id ?? 1;

            // Sample Row 1
            ws.Cell(2, 1).Value = "Example: What is the recommended first step in a skincare routine?";
            ws.Cell(2, 2).Value = sampleCatId;
            ws.Cell(2, 3).Value = 5;
            ws.Cell(2, 4).Value = 1;
            ws.Cell(2, 5).Value = "Gentle Cleanser";
            ws.Cell(2, 6).Value = "TRUE";
            ws.Cell(2, 7).Value = "Sunscreen only";
            ws.Cell(2, 8).Value = "FALSE";
            ws.Cell(2, 9).Value = "Chemical Peel";
            ws.Cell(2, 10).Value = "FALSE";
            ws.Cell(2, 11).Value = "Heavy Night Cream";
            ws.Cell(2, 12).Value = "FALSE";
            ws.Cell(2, 13).Value = "";

            // Sample Row 2
            ws.Cell(3, 1).Value = "Example: Which active ingredient is primarily used for hydration?";
            ws.Cell(3, 2).Value = sampleCatId;
            ws.Cell(3, 3).Value = 5;
            ws.Cell(3, 4).Value = 2;
            ws.Cell(3, 5).Value = "Hyaluronic Acid";
            ws.Cell(3, 6).Value = "TRUE";
            ws.Cell(3, 7).Value = "Salicylic Acid";
            ws.Cell(3, 8).Value = "FALSE";
            ws.Cell(3, 9).Value = "Benzoyl Peroxide";
            ws.Cell(3, 10).Value = "FALSE";
            ws.Cell(3, 11).Value = "Alcohol";
            ws.Cell(3, 12).Value = "FALSE";
            ws.Cell(3, 13).Value = "";

            ws.Columns().AdjustToContents();

            // Reference Sheet: Categories & Topics
            var refWs = workbook.Worksheets.Add("Categories_Topics_Guide");
            refWs.Cell(1, 1).Value = "CategoryId";
            refWs.Cell(1, 2).Value = "CategoryName";
            refWs.Cell(1, 3).Value = "ExamTypeId";
            refWs.Cell(1, 5).Value = "TopicId";
            refWs.Cell(1, 6).Value = "TopicName";
            refWs.Range("A1:C1").Style.Font.Bold = true;
            refWs.Range("E1:F1").Style.Font.Bold = true;

            int r = 2;
            foreach (var c in filteredCategories)
            {
                refWs.Cell(r, 1).Value = c.Id;
                refWs.Cell(r, 2).Value = c.CategoryName;
                refWs.Cell(r, 3).Value = c.ExamTypeId;
                r++;
            }

            using (var conn = new SqlConnection(_connectionString))
            {
                var topics = (await conn.QueryAsync<(int Id, string TopicName)>(
                    "SELECT Id, TopicName FROM dbo.Topics WITH (NOLOCK) ORDER BY Id ASC")).ToList();
                int tr = 2;
                foreach (var t in topics)
                {
                    refWs.Cell(tr, 5).Value = t.Id;
                    refWs.Cell(tr, 6).Value = t.TopicName;
                    tr++;
                }
            }
            refWs.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "ExamQuestionsTemplate.xlsx");
        }

        [HttpPost]
        public async Task<IActionResult> ImportQuestionsFromExcel(int examId, IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
                return Json(new { success = false, message = "Ù„Ù… ÙŠØªÙ… Ø§Ø®ØªÙŠØ§Ø± Ù…Ù„Ù." });

            if (examId <= 0)
                return Json(new { success = false, message = "ÙƒÙˆØ¯ Ø§Ù„Ø§Ù…ØªØ­Ø§Ù† ØºÙŠØ± ØµØ­ÙŠØ­." });

            try
            {
                using var workbook = new XLWorkbook(excelFile.OpenReadStream());
                var worksheet = workbook.Worksheets.First();
                var rows = worksheet.RowsUsed().Skip(1); // Skip header

                int successCount = 0;
                int totalRows = rows.Count();
                var errors = new List<string>();

                // Dynamic Column Mapping
                var headerRow = worksheet.Row(1);
                var colMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int c = 1; c <= worksheet.ColumnsUsed().Count(); c++)
                {
                    string h = headerRow.Cell(c).GetString()?.Trim().ToLower().Replace(" ", "").Replace("_", "");
                    if (!string.IsNullOrEmpty(h)) colMap[h] = c;
                }

                // Helper to get col index by name
                int GetCol(params string[] names) {
                    foreach(var n in names) {
                        string key = n.ToLower().Replace(" ", "").Replace("_", "");
                        if (colMap.ContainsKey(key)) return colMap[key];
                    }
                    return -1;
                }

                int qCol = GetCol("QuestionText", "Question", "Text");
                int catCol = GetCol("CategoryId", "Category", "CatId");
                int ptsCol = GetCol("Points", "Point", "Score");
                int diffCol = GetCol("Difficulty", "Diffculty");
                int topicCol = GetCol("TopicId", "Topic", "LectureTopic");

                if (qCol == -1) return Json(new { success = false, message = "Could not find 'Question Text' column in Excel." });

                foreach (var row in rows)
                {
                    try
                    {
                        string qText = row.Cell(qCol).GetString()?.Trim();
                        if (string.IsNullOrEmpty(qText)) continue;

                        // CategoryId
                        int categoryId = 0;
                        if (catCol != -1) {
                            string catVal = row.Cell(catCol).GetString()?.Trim();
                            int.TryParse(catVal, out categoryId);
                        }

                        if (categoryId <= 0)
                        {
                            errors.Add($"Row {row.RowNumber()}: Invalid or missing Category ID.");
                            continue;
                        }

                        // Points
                        int points = 0;
                        if (ptsCol != -1) int.TryParse(row.Cell(ptsCol).GetString(), out points);

                        // Validate Category matches Exam's ExamType
                        var exam = await _examService.GetExamByIdAsync(examId);
                        if (exam != null)
                        {
                            var category = (await _examService.GetAllCategoriesAsync()).FirstOrDefault(c => c.Id == categoryId);
                            if (category != null)
                            {
                                if (category.ExamTypeId != exam.ExamTypeId)
                                {
                                    errors.Add($"Row {row.RowNumber()}: Category '{category.CategoryName}' (ID {categoryId}) does not belong to this exam type.");
                                    continue; 
                                }
                            }
                            else
                            {
                                errors.Add($"Row {row.RowNumber()}: Category ID {categoryId} not found in database.");
                                continue;
                            }
                        }

                        // Difficulty
                        int difficulty = 1;
                        if (diffCol != -1) {
                            string diffStr = row.Cell(diffCol).GetString()?.Trim().ToLower();
                            if (diffStr == "mid" || diffStr == "medium" || diffStr == "2") difficulty = 2;
                            else if (diffStr == "hard" || diffStr == "3") difficulty = 3;
                        }

                        // Topic Id
                        int? topicId = null;
                        if (topicCol != -1) {
                            string tVal = row.Cell(topicCol).GetString()?.Trim();
                            if (!string.IsNullOrEmpty(tVal) && int.TryParse(tVal, out int tid) && tid > 0) topicId = tid;
                        }

                        // Add Question
                        int qId = await _examService.AddQuestionForExistingExamAsync(examId, qText, points, 1, difficulty, topicId);
                        await _examService.UpdateQuestionAsync(examId, qId, qText, points, difficulty, categoryId, topicId);

                        // Choices mapping
                        for (int i = 1; i <= 4; i++)
                        {
                            int cIdx = GetCol($"Choice{i}", $"Option{i}");
                            int isCorrIdx = GetCol($"IsCorrect{i}", $"Correct{i}");

                            if (cIdx != -1) {
                                string choiceText = row.Cell(cIdx).GetString()?.Trim();
                                if (string.IsNullOrEmpty(choiceText)) continue;

                                bool isCorrect = false;
                                if (isCorrIdx != -1) {
                                    string icStr = row.Cell(isCorrIdx).GetString()?.Trim().ToLower();
                                    isCorrect = (icStr == "true" || icStr == "1" || icStr == "yes" || icStr == "ØµØ­" || icStr == "ØµØ­ ");
                                }
                                await _examService.AddChoiceForExistingQuestionAsync(qId, choiceText, isCorrect);
                            }
                        }

                        successCount++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"Row {row.RowNumber()}: Error - {ex.Message}");
                    }
                }

                string message = $"Successfully imported {successCount} out of {totalRows} questions.";
                if (errors.Any())
                {
                    message += "\nErrors found:\n" + string.Join("\n", errors.Take(10));
                    if (errors.Count > 10) message += "\n...and more.";
                    return Json(new { success = successCount > 0, message, errors });
                }

                return Json(new { success = true, message = $"Successfully imported {successCount} questions." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Global error reading Excel: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DeactivatedUsers()
        {
            using var conn = new SqlConnection(_connectionString);
            var sql = @"
                SELECT 
                    U.Id,
                    U.UserName,
                    U.Email,
                    U.PhoneNumber AS Phone,
                    U.UserCode AS Code,
                    B.BranchName,
                    S.ShiftName,
                    U.IsActive
                FROM dbo.AspNetUsers U WITH(NOLOCK)
                LEFT JOIN dbo.Shifts S WITH(NOLOCK) ON S.Id = U.ShiftId
                LEFT JOIN dbo.Branches B WITH(NOLOCK) ON U.BranchId = B.Id
                WHERE U.IsActive = 0
                ORDER BY U.UserName;";
            var users = await conn.QueryAsync<dynamic>(sql);
            return View(users);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeactivateUserByCode(string userCode)
        {
            if (string.IsNullOrWhiteSpace(userCode))
            {
                return Json(new { success = false, message = "User code is required." });
            }

            using var conn = new SqlConnection(_connectionString);
            var user = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT Id, UserName FROM AspNetUsers WHERE UserCode = @UserCode", new { UserCode = userCode.Trim() });

            if (user == null)
            {
                return Json(new { success = false, message = $"User with code {userCode} not found." });
            }

            await _examService.DeactivateUserAsync((string)user.Id);
            return Json(new { success = true, message = $"User {user.UserName} has been deactivated successfully." });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportDeactivationsFromExcel(IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
            {
                return Json(new { success = false, message = "Please upload an Excel file." });
            }

            var successCount = 0;
            var notFoundCodes = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await excelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null) return Json(new { success = false, message = "Excel file has no worksheets." });

                var rows = worksheet.RowsUsed().Skip(1); // Assume row 1 is header
                using var conn = new SqlConnection(_connectionString);

                foreach (var row in rows)
                {
                    // Read first column (Code)
                    var codeVal = row.Cell(1).Value.ToString().Trim();
                    if (string.IsNullOrWhiteSpace(codeVal)) continue;

                    // Find user
                    var user = await conn.QueryFirstOrDefaultAsync<dynamic>(
                        "SELECT Id FROM AspNetUsers WHERE UserCode = @UserCode", new { UserCode = codeVal });

                    if (user != null)
                    {
                        await _examService.DeactivateUserAsync((string)user.Id);
                        successCount++;
                    }
                    else
                    {
                        notFoundCodes.Add(codeVal);
                    }
                }

                var msg = $"Deactivated {successCount} users successfully.";
                if (notFoundCodes.Any())
                {
                    msg += $" Codes not found: {string.Join(", ", notFoundCodes)}";
                }

                return Json(new { success = true, message = msg });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUserPermanently(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return Json(new { success = false, message = "User ID is required." });
            }

            try
            {
                await _examService.DeleteUserCascadeAsync(userId);
                return Json(new { success = true, message = "User and all associated data permanently deleted." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Companies()
        {
            using var conn = new SqlConnection(_connectionString);
            var list = await conn.QueryAsync<dynamic>(@"
                SELECT C.Id, C.Name, C.Description, C.Tagline, C.Email, C.CreatedAt, 
                       ISNULL(C.CompanyType, 'Medical') AS CompanyType,
                       ISNULL(C.IsVisibleOnHome, 1) AS IsVisibleOnHome,
                       C.LogoUrl, C.CoverImageUrl, C.Website, C.Phone, C.ContactPerson,
                       CASE 
                           WHEN EXISTS (SELECT 1 FROM dbo.AttendanceSessions S WHERE S.CompanyId = C.Id) THEN
                               (SELECT COUNT(DISTINCT CST.CompanyTraineeId) 
                                FROM dbo.CompanySessionTrainees CST 
                                JOIN dbo.AttendanceSessions S ON CST.SessionId = S.Id 
                                WHERE S.CompanyId = C.Id AND CST.ApprovalStatus = 'Approved')
                           ELSE
                               (SELECT COUNT(*) FROM CompanyTrainees CT WHERE CT.CompanyId = C.Id)
                       END as TraineeCount,
                       (SELECT COUNT(*) FROM CompanyProducts CP WHERE CP.CompanyId = C.Id) as ProductCount,
                       (SELECT COUNT(*) FROM AttendanceSessions S WHERE S.CompanyId = C.Id) as SessionCount
                FROM Companies C
                ORDER BY C.CreatedAt DESC");
            return View(list);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleCompanyHomeVisibility(int id, bool isVisible)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("UPDATE Companies SET IsVisibleOnHome = @IsVisible WHERE Id = @Id", new { Id = id, IsVisible = isVisible ? 1 : 0 });
                return Json(new { success = true, message = isVisible ? "Company will now appear on homepage ticker." : "Company is now hidden from homepage ticker." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCompany(string name, string description, string? tagline, string? companyType, string? website, string? phone, string? email, string? contactPerson, bool? isVisibleOnHome, IFormFile? logoFile, IFormFile? coverFile)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Json(new { success = false, message = "Company Name is required." });
            }

            try
            {
                var uploadsDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "companies");
                Directory.CreateDirectory(uploadsDir);

                string? logoUrl = null;
                if (logoFile != null && logoFile.Length > 0)
                {
                    var ext = Path.GetExtension(logoFile.FileName).ToLower();
                    var fileName = $"logo_{Guid.NewGuid():N}{ext}";
                    var filePath = Path.Combine(uploadsDir, fileName);
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await logoFile.CopyToAsync(stream);
                    logoUrl = $"/uploads/companies/{fileName}";
                }

                string? coverUrl = null;
                if (coverFile != null && coverFile.Length > 0)
                {
                    var ext = Path.GetExtension(coverFile.FileName).ToLower();
                    var fileName = $"cover_{Guid.NewGuid():N}{ext}";
                    var filePath = Path.Combine(uploadsDir, fileName);
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await coverFile.CopyToAsync(stream);
                    coverUrl = $"/uploads/companies/{fileName}";
                }

                string compType = string.IsNullOrWhiteSpace(companyType) ? "Medical" : companyType.Trim();

                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync(@"
                    INSERT INTO Companies (Name, Description, Tagline, CompanyType, LogoUrl, CoverImageUrl, Website, Phone, Email, ContactPerson, IsVisibleOnHome, CreatedAt) 
                    VALUES (@Name, @Description, @Tagline, @CompanyType, @LogoUrl, @CoverImageUrl, @Website, @Phone, @Email, @ContactPerson, @IsVisibleOnHome, @CreatedAt)",
                    new { 
                        Name = name.Trim(), 
                        Description = description?.Trim(), 
                        Tagline = tagline?.Trim(),
                        CompanyType = compType,
                        LogoUrl = logoUrl,
                        CoverImageUrl = coverUrl,
                        Website = website?.Trim(),
                        Phone = phone?.Trim(),
                        Email = email?.Trim(),
                        ContactPerson = contactPerson?.Trim(),
                        IsVisibleOnHome = isVisibleOnHome ?? true,
                        CreatedAt = DateTime.Now 
                    });

                return Json(new { success = true, message = "Company profile registered successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditCompany(int id, string name, string description, string? tagline, string? companyType, string? website, string? phone, string? email, string? contactPerson, bool? isVisibleOnHome, IFormFile? logoFile, IFormFile? coverFile)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Json(new { success = false, message = "Company Name is required." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var uploadsDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "companies");
                Directory.CreateDirectory(uploadsDir);

                string? logoUrl = null;
                if (logoFile != null && logoFile.Length > 0)
                {
                    var ext = Path.GetExtension(logoFile.FileName).ToLower();
                    var fileName = $"logo_{Guid.NewGuid():N}{ext}";
                    var filePath = Path.Combine(uploadsDir, fileName);
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await logoFile.CopyToAsync(stream);
                    logoUrl = $"/uploads/companies/{fileName}";
                }

                string? coverUrl = null;
                if (coverFile != null && coverFile.Length > 0)
                {
                    var ext = Path.GetExtension(coverFile.FileName).ToLower();
                    var fileName = $"cover_{Guid.NewGuid():N}{ext}";
                    var filePath = Path.Combine(uploadsDir, fileName);
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await coverFile.CopyToAsync(stream);
                    coverUrl = $"/uploads/companies/{fileName}";
                }

                string compType = string.IsNullOrWhiteSpace(companyType) ? "Medical" : companyType.Trim();

                var sql = @"
                    UPDATE Companies 
                    SET Name = @Name, 
                        Description = @Description, 
                        Tagline = @Tagline, 
                        CompanyType = @CompanyType, 
                        Website = @Website, 
                        Phone = @Phone, 
                        Email = @Email, 
                        ContactPerson = @ContactPerson,
                        IsVisibleOnHome = @IsVisibleOnHome" +
                        (logoUrl != null ? ", LogoUrl = @LogoUrl" : "") +
                        (coverUrl != null ? ", CoverImageUrl = @CoverImageUrl" : "") +
                    " WHERE Id = @Id";

                var rows = await conn.ExecuteAsync(sql, new {
                    Id = id,
                    Name = name.Trim(),
                    Description = description?.Trim(),
                    Tagline = tagline?.Trim(),
                    CompanyType = compType,
                    LogoUrl = logoUrl,
                    CoverImageUrl = coverUrl,
                    Website = website?.Trim(),
                    Phone = phone?.Trim(),
                    Email = email?.Trim(),
                    ContactPerson = contactPerson?.Trim(),
                    IsVisibleOnHome = isVisibleOnHome ?? true
                });

                return Json(new { success = rows > 0, message = rows > 0 ? "Company updated successfully." : "Company not found." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==========================================
        // COMPANY PRODUCTS & DRUGS MODULE (موديول الأدوية والمنتجات)
        // ==========================================

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> GetCompanyProducts(int companyId)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var products = await conn.QueryAsync<CompanyProductDto>(@"
                    SELECT Id, CompanyId, ProductName, GenericName, Category, DosageForm, Price, Description, ImageUrl, IsActive, CreatedAt
                    FROM CompanyProducts
                    WHERE CompanyId = @CompanyId
                    ORDER BY CreatedAt DESC", new { CompanyId = companyId });
                return Json(new { success = true, data = products });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveCompanyProduct([FromForm] CompanyProductDto dto, IFormFile? productImage)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.ProductName) || dto.CompanyId <= 0)
            {
                return Json(new { success = false, message = "Product Name and Company are required." });
            }

            try
            {
                string? imgUrl = dto.ImageUrl;
                if (productImage != null && productImage.Length > 0)
                {
                    var uploadsDir = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "products");
                    Directory.CreateDirectory(uploadsDir);
                    var ext = Path.GetExtension(productImage.FileName).ToLower();
                    var fileName = $"{Guid.NewGuid():N}{ext}";
                    var filePath = Path.Combine(uploadsDir, fileName);
                    using var stream = new FileStream(filePath, FileMode.Create);
                    await productImage.CopyToAsync(stream);
                    imgUrl = $"/uploads/products/{fileName}";
                }

                using var conn = new SqlConnection(_connectionString);
                if (dto.Id <= 0)
                {
                    // Insert
                    await conn.ExecuteAsync(@"
                        INSERT INTO CompanyProducts (CompanyId, ProductName, GenericName, Category, DosageForm, Price, Description, ImageUrl, IsActive, CreatedAt)
                        VALUES (@CompanyId, @ProductName, @GenericName, @Category, @DosageForm, @Price, @Description, @ImageUrl, 1, GETDATE())",
                        new {
                            CompanyId = dto.CompanyId,
                            ProductName = dto.ProductName.Trim(),
                            GenericName = dto.GenericName?.Trim(),
                            Category = dto.Category?.Trim(),
                            DosageForm = dto.DosageForm?.Trim(),
                            Price = dto.Price,
                            Description = dto.Description?.Trim(),
                            ImageUrl = imgUrl
                        });
                    return Json(new { success = true, message = "Product / Drug added successfully." });
                }
                else
                {
                    // Update
                    await conn.ExecuteAsync(@"
                        UPDATE CompanyProducts 
                        SET ProductName = @ProductName, GenericName = @GenericName, Category = @Category,
                            DosageForm = @DosageForm, Price = @Price, Description = @Description,
                            ImageUrl = COALESCE(@ImageUrl, ImageUrl)
                        WHERE Id = @Id",
                        new {
                            Id = dto.Id,
                            ProductName = dto.ProductName.Trim(),
                            GenericName = dto.GenericName?.Trim(),
                            Category = dto.Category?.Trim(),
                            DosageForm = dto.DosageForm?.Trim(),
                            Price = dto.Price,
                            Description = dto.Description?.Trim(),
                            ImageUrl = imgUrl
                        });
                    return Json(new { success = true, message = "Product updated successfully." });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCompanyProduct(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var rows = await conn.ExecuteAsync("DELETE FROM CompanyProducts WHERE Id = @Id", new { Id = id });
                return Json(new { success = rows > 0, message = rows > 0 ? "Product removed successfully." : "Product not found." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleCompanyProductStatus(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var rows = await conn.ExecuteAsync("UPDATE CompanyProducts SET IsActive = CASE WHEN IsActive = 1 THEN 0 ELSE 1 END WHERE Id = @Id", new { Id = id });
                return Json(new { success = rows > 0 });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> FixSwapped()
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.ExecuteAsync("UPDATE CompanyTrainees SET FullName = UserCode, UserCode = FullName");
            return Json(new { success = true, message = "Data fixed!" });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ClearCompanyTrainees(int companyId)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                // We should also delete UserAttendance for these trainees so we don't violate FK if it exists
                await conn.ExecuteAsync("DELETE FROM UserAttendance WHERE CompanyTraineeId IN (SELECT Id FROM CompanyTrainees WHERE CompanyId = @Id)", new { Id = companyId });
                await conn.ExecuteAsync("DELETE FROM CompanyTrainees WHERE CompanyId = @Id", new { Id = companyId });
                return Json(new { success = true, message = "All trainees for this company have been deleted successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCompany(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                // 1. Delete all user attendance records tied to sessions belonging to this company
                await conn.ExecuteAsync("DELETE FROM UserAttendance WHERE SessionId IN (SELECT Id FROM AttendanceSessions WHERE CompanyId = @Id)", new { Id = id });
                
                // 2. Delete all sessions belonging to this company
                await conn.ExecuteAsync("DELETE FROM AttendanceSessions WHERE CompanyId = @Id", new { Id = id });
                
                // 3. Delete company trainees
                await conn.ExecuteAsync("DELETE FROM CompanyTrainees WHERE CompanyId = @Id", new { Id = id });
                
                // 4. Delete legacy company users mapping (just in case)
                await conn.ExecuteAsync("DELETE FROM CompanyUsers WHERE CompanyId = @Id", new { Id = id });
                
                // 4. Finally delete the company itself
                await conn.ExecuteAsync("DELETE FROM Companies WHERE Id = @Id", new { Id = id });

                return Json(new { success = true, message = "Company and all associated data wiped successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetCompanyTrainees(int companyId)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var initSql = @"
                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'CompanyTrainees')
                    BEGIN
                        CREATE TABLE CompanyTrainees (
                            Id INT IDENTITY(1,1) PRIMARY KEY,
                            CompanyId INT NOT NULL,
                            FullName NVARCHAR(255) NOT NULL,
                            UserCode NVARCHAR(50),
                            JobTitle NVARCHAR(100),
                            BranchName NVARCHAR(100),
                            Email NVARCHAR(255),
                            Phone NVARCHAR(50),
                            CreatedAt DATETIME DEFAULT GETDATE()
                        );
                    END
                ";
                await conn.ExecuteAsync(initSql);

                var trainees = await conn.QueryAsync<dynamic>(@"
                    SELECT Id, FullName as UserName, UserCode, Email, Phone, JobTitle as RoleName, BranchName
                    FROM CompanyTrainees
                    WHERE CompanyId = @CompanyId
                    ORDER BY FullName", new { CompanyId = companyId });

                return Json(new { success = true, data = trainees });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteCompanyTrainee(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("DELETE FROM UserAttendance WHERE CompanyTraineeId = @Id", new { Id = id });
                var rows = await conn.ExecuteAsync("DELETE FROM CompanyTrainees WHERE Id = @Id", new { Id = id });
                return Json(new { success = rows > 0, message = rows > 0 ? "Trainee removed successfully." : "Trainee not found." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportCompanyTraineesFromExcel(int companyId, IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
            {
                return Json(new { success = false, message = "Please upload an Excel file." });
            }

            try
            {
                using var memoryStream = new MemoryStream();
                await excelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null) return Json(new { success = false, message = "Excel file has no worksheets." });

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                // Try to find the header row in the first 3 rows
                for (int r = 1; r <= 3; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val)) headers[val] = col;
                    }
                    if (headers.ContainsKey("الكود") || headers.ContainsKey("Code") || headers.ContainsKey("الاسم") || headers.ContainsKey("Name") ||
                        headers.ContainsKey("Full Name") || headers.ContainsKey("User Code") || headers.ContainsKey("FullName") || headers.ContainsKey("UserCode"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    // 1. Exact match first
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    // 2. Normalized match (remove spaces, underscores, dashes)
                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }
                    return null;
                }

                var colUserCode = GetCol("UserCode", "User Code", "Code", "الكود", "كود", "كود المتدرب");
                var colFullName = GetCol("FullName", "Full Name", "Name", "UserName", "User Name", "الاسم", "اسم المتدرب", "الاسم ثلاثي", "الاسم بالكامل");
                var colBranchName = GetCol("BranchName", "Branch Name", "Branch", "Location", "الفرع", "اسم الفرع", "فرع", "المنطقة", "منطقة");
                var colJobTitle = GetCol("JobTitle", "Job Title", "Role", "RoleName", "Role Name", "الوظيفة", "وظيفة", "الوظيفه");
                var colEmail = GetCol("Email", "E-mail", "Mail", "البريد", "البريد الإلكتروني", "البريد الالكتروني", "ايميل", "إيميل");
                var colPhone = GetCol("Phone", "PhoneNumber", "Phone Number", "Mobile", "التليفون", "تليفون", "الموبايل", "موبايل", "الهاتف", "رقم الهاتف");

                var missingColumns = new List<string>();
                if (colFullName == null) missingColumns.Add("FullName (الاسم)");
                if (colUserCode == null) missingColumns.Add("UserCode (الكود)");
                if (colBranchName == null) missingColumns.Add("BranchName (الفرع/المنطقة)");
                if (colJobTitle == null) missingColumns.Add("JobTitle (الوظيفة/Role)");
                if (colEmail == null) missingColumns.Add("Email (البريد)");
                if (colPhone == null) missingColumns.Add("Phone (التليفون/الموبايل)");

                if (missingColumns.Any())
                {
                    var missingStr = string.Join(", ", missingColumns);
                    return Json(new { 
                        success = false, 
                        message = $"الملف المرفوع تنقصه الأعمدة التالية أو لم يتم التعرف عليها: <br/><strong class='text-rose-600'>{missingStr}</strong>.<br/><br/>" +
                                  "الأعمدة المطلوبة والمسميات المقبولة في ملف المتدربين هي:<br/>" +
                                  "1. <b>الاسم</b> (Name أو Full Name أو الاسم)<br/>" +
                                  "2. <b>الكود</b> (Code أو UserCode أو الكود)<br/>" +
                                  "3. <b>الفرع/المنطقة</b> (Branch أو Location أو الفرع أو المنطقة)<br/>" +
                                  "4. <b>الوظيفة</b> (JobTitle أو Role أو الوظيفة)<br/>" +
                                  "5. <b>البريد</b> (Email أو البريد)<br/>" +
                                  "6. <b>التليفون</b> (Phone أو Mobile أو التليفون أو رقم)"
                    });
                }

                int nameColIndex = colFullName.Value;
                int codeColIndex = colUserCode.Value;
                int jobColIndex = colJobTitle.Value;
                int branchColIndex = colBranchName.Value;
                int emailColIndex = colEmail.Value;
                int phoneColIndex = colPhone.Value;

                var initSql = @"
                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'CompanyTrainees')
                    BEGIN
                        CREATE TABLE CompanyTrainees (
                            Id INT IDENTITY(1,1) PRIMARY KEY,
                            CompanyId INT NOT NULL,
                            FullName NVARCHAR(255) NOT NULL,
                            UserCode NVARCHAR(50),
                            JobTitle NVARCHAR(100),
                            BranchName NVARCHAR(100),
                            Email NVARCHAR(255),
                            Phone NVARCHAR(50),
                            CreatedAt DATETIME DEFAULT GETDATE()
                        );
                    END
                    IF NOT EXISTS(SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('UserAttendance') AND name = 'CompanyTraineeId')
                    BEGIN
                        ALTER TABLE UserAttendance ADD CompanyTraineeId INT NULL;
                    END
                ";
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await conn.ExecuteAsync(initSql);

                var rows = worksheet.RowsUsed().Skip(headerRow); // Skip headers

                int added = 0;
                int updated = 0;

                foreach (var row in rows)
                {
                    var userCode = row.Cell(codeColIndex).Value.ToString().Trim();
                    if (string.IsNullOrWhiteSpace(userCode)) continue;

                    var fullName = row.Cell(nameColIndex).Value.ToString().Trim();
                    var branchName = row.Cell(branchColIndex).Value.ToString().Trim();
                    var jobTitle = row.Cell(jobColIndex).Value.ToString().Trim();
                    var email = row.Cell(emailColIndex).Value.ToString().Trim();
                    var phone = row.Cell(phoneColIndex).Value.ToString().Trim();

                    var existingId = await conn.QueryFirstOrDefaultAsync<int?>(
                        "SELECT Id FROM CompanyTrainees WHERE CompanyId = @CompanyId AND UserCode = @UserCode",
                        new { CompanyId = companyId, UserCode = userCode }
                    );

                    if (existingId.HasValue)
                    {
                        await conn.ExecuteAsync(@"
                            UPDATE CompanyTrainees 
                            SET FullName = @FullName, JobTitle = @JobTitle, BranchName = @BranchName, Email = @Email, Phone = @Phone 
                            WHERE Id = @Id",
                            new { Id = existingId.Value, FullName = fullName, JobTitle = jobTitle, BranchName = branchName, Email = email, Phone = phone });
                        updated++;
                    }
                    else
                    {
                        await conn.ExecuteAsync(@"
                            INSERT INTO CompanyTrainees (CompanyId, FullName, UserCode, JobTitle, BranchName, Email, Phone) 
                            VALUES (@CompanyId, @FullName, @UserCode, @JobTitle, @BranchName, @Email, @Phone)",
                            new { CompanyId = companyId, FullName = string.IsNullOrWhiteSpace(fullName) ? userCode : fullName, UserCode = userCode, JobTitle = jobTitle, BranchName = branchName, Email = email, Phone = phone });
                        added++;
                    }
                }

                return Json(new { success = true, message = $"Import complete! Added {added} new trainees and updated {updated} existing." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet]
        public IActionResult DownloadTraineesTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Trainees Template");
                
                // Add header row
                worksheet.Cell(1, 1).Value = "Full Name";
                worksheet.Cell(1, 2).Value = "User Code";
                worksheet.Cell(1, 3).Value = "Job Title";
                worksheet.Cell(1, 4).Value = "Branch";
                worksheet.Cell(1, 5).Value = "Email";
                worksheet.Cell(1, 6).Value = "Phone";

                // Format header row to look professional
                var headerRange = worksheet.Range("A1:F1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e293b"); // Slate 800
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                
                // Set borders for first 15 rows for clean entry appearance
                for (int row = 2; row <= 15; row++)
                {
                    for (int col = 1; col <= 6; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1"); // Slate 300
                    }
                }
                
                // Pre-adjust column widths
                worksheet.Column(1).Width = 30; // Full Name
                worksheet.Column(2).Width = 15; // User Code
                worksheet.Column(3).Width = 25; // Job Title
                worksheet.Column(4).Width = 20; // Branch
                worksheet.Column(5).Width = 30; // Email
                worksheet.Column(6).Width = 20; // Phone

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Trainees_Import_Template.xlsx");
                }
            }
        }

        [HttpGet]
        public IActionResult DownloadPersonnelTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Personnel Template");
                
                // Add header row
                worksheet.Cell(1, 1).Value = "UserName";
                worksheet.Cell(1, 2).Value = "Email";
                worksheet.Cell(1, 3).Value = "Password";
                worksheet.Cell(1, 4).Value = "Phone";
                worksheet.Cell(1, 5).Value = "RoleName";
                worksheet.Cell(1, 6).Value = "UserCode";
                worksheet.Cell(1, 7).Value = "BranchCode";
                worksheet.Cell(1, 8).Value = "ShiftIdentity";
                worksheet.Cell(1, 9).Value = "Department";

                // Format header row to look professional
                var headerRange = worksheet.Range("A1:I1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a"); // Slate 900
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                // Add sample entries (Row 2 & 3) to guide users clearly
                worksheet.Cell(2, 1).Value = "أحمد محمد علي";
                worksheet.Cell(2, 2).Value = "ahmed.ali@eltarshouby.com";
                worksheet.Cell(2, 3).Value = "Pass@123456";
                worksheet.Cell(2, 4).Value = "01012345678";
                worksheet.Cell(2, 5).Value = "Pharmacist";
                worksheet.Cell(2, 6).Value = "5636";
                worksheet.Cell(2, 7).Value = "GESH-01"; // Branch code example
                worksheet.Cell(2, 8).Value = "M12";     // Shift identity example
                worksheet.Cell(2, 9).Value = "Medical";

                worksheet.Cell(3, 1).Value = "سارة إبراهيم حسن";
                worksheet.Cell(3, 2).Value = "sara.ibrahim@eltarshouby.com";
                worksheet.Cell(3, 3).Value = "Pass@123456";
                worksheet.Cell(3, 4).Value = "01198765432";
                worksheet.Cell(3, 5).Value = "Assistant";
                worksheet.Cell(3, 6).Value = "5637";
                worksheet.Cell(3, 7).Value = "الجيش"; // Branch name example
                worksheet.Cell(3, 8).Value = "MO3";   // Shift identity example
                worksheet.Cell(3, 9).Value = "Pharmacy";

                var sampleRange = worksheet.Range("A2:I3");
                sampleRange.Style.Font.Italic = true;
                sampleRange.Style.Font.FontColor = XLColor.FromHtml("#475569"); // Slate 600
                sampleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#f8fafc"); // Slate 50
                
                // Set borders for first 20 rows for clean entry appearance
                for (int row = 2; row <= 20; row++)
                {
                    for (int col = 1; col <= 9; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1"); // Slate 300
                    }
                }
                
                // Pre-adjust column widths
                worksheet.Column(1).Width = 26; // UserName
                worksheet.Column(2).Width = 32; // Email
                worksheet.Column(3).Width = 18; // Password
                worksheet.Column(4).Width = 18; // Phone
                worksheet.Column(5).Width = 18; // RoleName
                worksheet.Column(6).Width = 16; // UserCode
                worksheet.Column(7).Width = 24; // BranchCode
                worksheet.Column(8).Width = 20; // ShiftIdentity
                worksheet.Column(9).Width = 22; // Department

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Personnel_Import_Template.xlsx");
                }
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadBranchUpdateTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Branch Update Template");

                // Headers: كود الموظف + كود الفرع المنقول ليه
                worksheet.Cell(1, 1).Value = "كود الموظف";
                worksheet.Cell(1, 2).Value = "كود الفرع المنقول ليه";

                // Format header row to look professional
                var headerRange = worksheet.Range("A1:B1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a"); // Slate 900
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                // Set borders for rows 2 to 20
                for (int row = 2; row <= 20; row++)
                {
                    for (int col = 1; col <= 2; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1"); // Slate 300
                    }
                }

                // Retrieve active branches to populate sample rows and guide sheet
                var allBranches = (await _examService.GetAllBranchesAsync())
                    .Where(b => (b.IsActive ?? true) && !string.IsNullOrWhiteSpace(b.BranchCode))
                    .OrderBy(b => b.BranchCode)
                    .ToList();

                var sampleCodes = allBranches.Where(b => b.BranchCode != "N/A").Take(4).ToList();
                if (sampleCodes.Count >= 2)
                {
                    worksheet.Cell(2, 1).Value = "1001";
                    worksheet.Cell(2, 2).Value = sampleCodes[0].BranchCode;
                    worksheet.Cell(3, 1).Value = "1002";
                    worksheet.Cell(3, 2).Value = sampleCodes[1].BranchCode;
                }
                else
                {
                    worksheet.Cell(2, 1).Value = "1001";
                    worksheet.Cell(2, 2).Value = "001Mang";
                    worksheet.Cell(3, 1).Value = "1002";
                    worksheet.Cell(3, 2).Value = "002AM";
                }

                // Pre-adjust column widths
                worksheet.Column(1).Width = 22; // كود الموظف
                worksheet.Column(2).Width = 30; // كود الفرع المنقول ليه

                // Guide Sheet: List of all active system branches and their codes for easy reference
                var guideSheet = workbook.Worksheets.Add("Active Branches Guide");
                guideSheet.Cell(1, 1).Value = "Branch Code (كود الفرع)";
                guideSheet.Cell(1, 2).Value = "Branch Name (اسم الفرع)";

                var guideHeader = guideSheet.Range("A1:B1");
                guideHeader.Style.Font.Bold = true;
                guideHeader.Style.Font.FontColor = XLColor.White;
                guideHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#4338ca"); // Indigo 700
                guideHeader.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                int gRow = 2;
                foreach (var b in allBranches)
                {
                    guideSheet.Cell(gRow, 1).Value = b.BranchCode ?? "";
                    guideSheet.Cell(gRow, 2).Value = b.BranchName ?? "";
                    guideSheet.Cell(gRow, 1).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    guideSheet.Cell(gRow, 1).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    guideSheet.Cell(gRow, 2).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    guideSheet.Cell(gRow, 2).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    gRow++;
                }

                guideSheet.Column(1).Width = 25;
                guideSheet.Column(2).Width = 35;

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Branch_Update_Template.xlsx");
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportBranchUpdatesFromExcel(IFormFile branchExcelFile)
        {
            if (branchExcelFile == null || branchExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "يرجى اختيار ملف إكسيل (.xlsx أو .xls)." });
            }

            var ext = Path.GetExtension(branchExcelFile.FileName);
            if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "صيغة الملف غير مدعومة. يرجى رفع ملف إكسيل بصيغة .xlsx." });
            }

            var successCount = 0;
            var skippedCount = 0;
            var errorLines = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await branchExcelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return Json(new { success = false, message = "ملف الإكسيل لا يحتوي على أي صفحات عمل." });
                }

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                // Detect header row in first 5 rows
                for (int r = 1; r <= 5; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val))
                        {
                            headers[val] = col;
                        }
                    }

                    if (headers.ContainsKey("كود الموظف") || headers.ContainsKey("كود الفرع المنقول ليه") ||
                        headers.ContainsKey("كود الفرع المنقول اليه") || headers.ContainsKey("UserCode") || 
                        headers.ContainsKey("Code") || headers.ContainsKey("كود") || 
                        headers.ContainsKey("BranchCode") || headers.ContainsKey("BranchName") || headers.ContainsKey("Branch") || 
                        headers.ContainsKey("الفرع") || headers.ContainsKey("كود الفرع") || headers.ContainsKey("Usercode") || 
                        headers.ContainsKey("EmployeeCode"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    // 1. Exact match
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    // 2. Normalized match (remove spaces, underscores, dashes)
                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                var colUserCode = GetCol("كود الموظف", "كود المستخدم", "كود المتدرب", "UserCode", "User Code", "Code", "الكود", "كود", "Usercode", "ID", "EmployeeCode", "NationalId");
                var colBranchCode = GetCol("كود الفرع المنقول ليه", "كود الفرع المنقول اليه", "الفرع المنقول ليه", "الفرع المنقول اليه", "BranchCode", "Branch Code", "Branch_Code", "كود الفرع", "كود فرع", "رمز الفرع", "BranchName", "Branch Name", "Branch", "Location", "الفرع", "اسم الفرع", "اسم branch", "branch", "فرع", "المنطقة");

                var missingColumns = new List<string>();
                if (colUserCode == null) missingColumns.Add("كود الموظف (UserCode)");
                if (colBranchCode == null) missingColumns.Add("كود الفرع المنقول ليه (BranchCode)");

                if (missingColumns.Any())
                {
                    var missingStr = string.Join(", ", missingColumns);
                    return Json(new
                    {
                        success = false,
                        message = $"الملف المرفوع تنقصه الأعمدة التالية أو لم يتم التعرف عليها: <br/><strong class='text-rose-600'>{missingStr}</strong>.<br/><br/>الأعمدة المطلوبة:<br/>1. <b>كود الموظف</b> (أو UserCode)<br/>2. <b>كود الفرع المنقول ليه</b> (أو BranchCode)"
                    });
                }

                var branchList = (await _examService.GetAllBranchesAsync())
                    .Select(b => (
                        Id: int.TryParse(b.Id, out var bid) ? bid : 0,
                        Name: (b.BranchName ?? "").Trim(),
                        Code: (b.BranchCode ?? "").Trim()))
                    .Where(b => b.Id > 0 && (!string.IsNullOrEmpty(b.Name) || !string.IsNullOrEmpty(b.Code)))
                    .ToList();

                var branchIdByExcelValue = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var cellCode = worksheet.Cell(row, colUserCode.Value);
                    string rawUserCode = null;
                    if (cellCode.DataType == XLDataType.Number)
                    {
                        rawUserCode = ((long)cellCode.GetDouble()).ToString();
                    }
                    else
                    {
                        rawUserCode = cellCode.Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawUserCode) && double.TryParse(rawUserCode, out var dCode))
                        {
                            rawUserCode = ((long)dCode).ToString();
                        }
                    }

                    var cellBranch = worksheet.Cell(row, colBranchCode.Value);
                    string rawBranchVal = null;
                    if (cellBranch.DataType == XLDataType.Number)
                    {
                        rawBranchVal = ((long)cellBranch.GetDouble()).ToString();
                    }
                    else
                    {
                        rawBranchVal = cellBranch.Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawBranchVal) && double.TryParse(rawBranchVal, out var dBranch))
                        {
                            rawBranchVal = ((long)dBranch).ToString();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode) && string.IsNullOrWhiteSpace(rawBranchVal))
                    {
                        continue; // Empty row
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode))
                    {
                        errorLines.Add($"السطر {row}: كود الموظف (UserCode) فارغ.");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(rawBranchVal))
                    {
                        errorLines.Add($"السطر {row}: كود الفرع فارغ للموظف صاحب الكود '{rawUserCode}'.");
                        continue;
                    }

                    string cleanUserCode = rawUserCode.Trim();

                    // Resolve Branch by BranchCode first, then numeric code, then fallback to NameResolver
                    int? branchId = null;
                    if (!branchIdByExcelValue.TryGetValue(rawBranchVal, out branchId))
                    {
                        // 1. Exact match on BranchCode
                        var byCode = branchList.FirstOrDefault(b => !string.IsNullOrEmpty(b.Code) && string.Equals(b.Code, rawBranchVal, StringComparison.OrdinalIgnoreCase));
                        if (byCode.Id > 0)
                        {
                            branchId = byCode.Id;
                        }
                        // 2. Numeric match if code is numeric (e.g. 5 vs 005)
                        else if (long.TryParse(rawBranchVal, out var numCode))
                        {
                            var byNum = branchList.FirstOrDefault(b => !string.IsNullOrEmpty(b.Code) && long.TryParse(b.Code, out var bNum) && bNum == numCode);
                            if (byNum.Id > 0)
                            {
                                branchId = byNum.Id;
                            }
                        }

                        // 3. Fallback to BranchNameResolver (exact name or normalized name)
                        if (!branchId.HasValue)
                        {
                            branchId = BranchNameResolver.ResolveBranchId(rawBranchVal, branchList);
                        }

                        branchIdByExcelValue[rawBranchVal] = branchId;
                    }

                    if (!branchId.HasValue)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على فرع بالكود '{rawBranchVal}' في النظام (كود الموظف: {cleanUserCode}).");
                        continue;
                    }

                    // Find matching user(s) by UserCode
                    var userRows = (await conn.QueryAsync<dynamic>(@"
                        SELECT Id, FullName, UserName, UserCode, BranchId 
                        FROM AspNetUsers 
                        WHERE LTRIM(RTRIM(UserCode)) = @Code 
                           OR (TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT) AND @Code NOT LIKE '%[^0-9]%')",
                        new { Code = cleanUserCode })).ToList();

                    if (userRows.Count == 0)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على موظف بالكود '{cleanUserCode}'.");
                        continue;
                    }

                    bool anyUpdated = false;
                    foreach (var u in userRows)
                    {
                        string userId = (string)u.Id;
                        int? currentBranchId = u.BranchId != null ? (int?)u.BranchId : null;

                        if (currentBranchId != branchId.Value)
                        {
                            string adminName = User.Identity?.Name ?? "Admin";
                            await conn.ExecuteAsync(@"
                                UPDATE AspNetUsers 
                                SET BranchId = @BranchId,
                                    UpdatedAt = GETDATE(),
                                    UpdatedBy = @AdminName
                                WHERE Id = @UserId", 
                                new { BranchId = branchId.Value, AdminName = adminName, UserId = userId });
                            anyUpdated = true;
                        }
                    }

                    if (anyUpdated)
                    {
                        successCount++;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }

                var msg = $"تم تحديث فرع {successCount} موظف بنجاح.";
                if (skippedCount > 0)
                {
                    msg += $" (تم تخطي {skippedCount} لأنهم مسجلين بالفعل بنفس الفرع)";
                }

                return Json(new
                {
                    success = true,
                    updatedCount = successCount,
                    skippedCount = skippedCount,
                    errors = errorLines,
                    message = msg
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملف الإكسيل: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadShiftUpdateTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Shift Update Template");

                // Headers: كود الموظف + اسم أو كود الشيفت
                worksheet.Cell(1, 1).Value = "كود الموظف";
                worksheet.Cell(1, 2).Value = "اسم أو كود الشيفت";

                // Format header row
                var headerRange = worksheet.Range("A1:B1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a"); // Slate 900
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                // Sample rows
                worksheet.Cell(2, 1).Value = "1001";
                worksheet.Cell(2, 2).Value = "morning shift";
                worksheet.Cell(3, 1).Value = "1002";
                worksheet.Cell(3, 2).Value = "Mid shift";
                worksheet.Cell(4, 1).Value = "1003";
                worksheet.Cell(4, 2).Value = "Evening shift";

                // Set borders
                for (int row = 2; row <= 20; row++)
                {
                    for (int col = 1; col <= 2; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                }

                worksheet.Column(1).Width = 22; // كود الموظف
                worksheet.Column(2).Width = 30; // اسم أو كود الشيفت

                // Guide Sheet: List of all active system shifts
                using var conn = new SqlConnection(_connectionString);
                var allShifts = (await conn.QueryAsync<ShiftDto>(
                    "SELECT Id, ShiftName, StartTime, EndTime FROM Shifts ORDER BY StartTime ASC")).ToList();

                var guideSheet = workbook.Worksheets.Add("Active Shifts Guide");
                guideSheet.Cell(1, 1).Value = "Shift ID (كود الشيفت)";
                guideSheet.Cell(1, 2).Value = "Shift Name (اسم الشيفت)";
                guideSheet.Cell(1, 3).Value = "Start Time (من)";
                guideSheet.Cell(1, 4).Value = "End Time (إلى)";
                guideSheet.Cell(1, 5).Value = "Duration (عدد الساعات)";

                var guideHeader = guideSheet.Range("A1:E1");
                guideHeader.Style.Font.Bold = true;
                guideHeader.Style.Font.FontColor = XLColor.White;
                guideHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#d97706"); // Amber 600
                guideHeader.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                int gRow = 2;
                foreach (var s in allShifts)
                {
                    guideSheet.Cell(gRow, 1).Value = s.Id;
                    guideSheet.Cell(gRow, 2).Value = s.ShiftName ?? "";
                    guideSheet.Cell(gRow, 3).Value = s.StartTime.ToString(@"hh\:mm");
                    guideSheet.Cell(gRow, 4).Value = s.EndTime.ToString(@"hh\:mm");
                    guideSheet.Cell(gRow, 5).Value = s.DurationHours + " hrs" + (s.IsOvernight ? " (Overnight)" : "");

                    for (int c = 1; c <= 5; c++)
                    {
                        guideSheet.Cell(gRow, c).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        guideSheet.Cell(gRow, c).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                    gRow++;
                }

                guideSheet.Column(1).Width = 18;
                guideSheet.Column(2).Width = 28;
                guideSheet.Column(3).Width = 18;
                guideSheet.Column(4).Width = 18;
                guideSheet.Column(5).Width = 24;

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Shift_Update_Template.xlsx");
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportShiftUpdatesFromExcel(IFormFile shiftExcelFile)
        {
            if (shiftExcelFile == null || shiftExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "يرجى اختيار ملف إكسيل (.xlsx أو .xls)." });
            }

            var ext = Path.GetExtension(shiftExcelFile.FileName);
            if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "صيغة الملف غير مدعومة. يرجى رفع ملف إكسيل بصيغة .xlsx." });
            }

            var successCount = 0;
            var skippedCount = 0;
            var errorLines = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await shiftExcelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return Json(new { success = false, message = "ملف الإكسيل لا يحتوي على أي صفحات عمل." });
                }

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                // Detect header row in first 5 rows
                for (int r = 1; r <= 5; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val))
                        {
                            headers[val] = col;
                        }
                    }

                    if (headers.ContainsKey("كود الموظف") || headers.ContainsKey("UserCode") || 
                        headers.ContainsKey("Code") || headers.ContainsKey("كود") || 
                        headers.ContainsKey("EmployeeCode") || headers.ContainsKey("Shift") || 
                        headers.ContainsKey("ShiftName") || headers.ContainsKey("ShiftId") || 
                        headers.ContainsKey("الشيفت") || headers.ContainsKey("اسم الشيفت") || 
                        headers.ContainsKey("كود الشيفت") || headers.ContainsKey("الوردية"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                int? colUserCode = GetCol("كود الموظف", "UserCode", "Code", "كود", "EmployeeCode", "كود المستخدم", "User Code");
                int? colShift = GetCol("اسم أو كود الشيفت", "Shift", "ShiftName", "ShiftId", "الشيفت", "اسم الشيفت", "كود الشيفت", "الوردية", "اسم الوردية", "كود الوردية", "Shift Window", "Shift_Name");
                int? colShiftStart = GetCol("StartTime", "Start Time", "وقت البداية", "بداية الشيفت", "من", "From");
                int? colShiftEnd = GetCol("EndTime", "End Time", "وقت النهاية", "نهاية الشيفت", "إلى", "الى", "To");

                var missingColumns = new List<string>();
                if (colUserCode == null) missingColumns.Add("كود الموظف (UserCode)");
                if (colShift == null) missingColumns.Add("اسم أو كود الشيفت (ShiftName or ShiftId)");

                if (missingColumns.Any())
                {
                    var missingStr = string.Join(", ", missingColumns);
                    return Json(new
                    {
                        success = false,
                        message = $"الملف المرفوع تنقصه الأعمدة التالية أو لم يتم التعرف عليها: <br/><strong class='text-rose-600'>{missingStr}</strong>.<br/><br/>الأعمدة المطلوبة:<br/>1. <b>كود الموظف</b> (UserCode)<br/>2. <b>اسم أو كود الشيفت</b> (ShiftName أو ShiftId)"
                    });
                }

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var allShifts = (await conn.QueryAsync<ShiftDto>(
                    "SELECT Id, ShiftName, StartTime, EndTime FROM Shifts")).ToList();

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var cellCode = worksheet.Cell(row, colUserCode.Value);
                    string rawUserCode = null;
                    if (cellCode.DataType == XLDataType.Number)
                    {
                        rawUserCode = ((long)cellCode.GetDouble()).ToString();
                    }
                    else
                    {
                        rawUserCode = cellCode.Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawUserCode) && double.TryParse(rawUserCode, out var dCode))
                        {
                            rawUserCode = ((long)dCode).ToString();
                        }
                    }

                    var cellShift = worksheet.Cell(row, colShift.Value);
                    string rawShiftVal = null;
                    if (cellShift.DataType == XLDataType.Number)
                    {
                        rawShiftVal = ((long)cellShift.GetDouble()).ToString();
                    }
                    else
                    {
                        rawShiftVal = cellShift.Value.ToString()?.Trim();
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode) && string.IsNullOrWhiteSpace(rawShiftVal))
                    {
                        continue; // Empty row
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode))
                    {
                        errorLines.Add($"السطر {row}: كود الموظف فارغ.");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(rawShiftVal))
                    {
                        errorLines.Add($"السطر {row}: اسم أو كود الشيفت فارغ للموظف صاحب الكود '{rawUserCode}'.");
                        continue;
                    }

                    string cleanUserCode = rawUserCode.Trim();
                    string cleanShiftVal = rawShiftVal.Trim();

                    TimeSpan? parsedRowStart = null;
                    TimeSpan? parsedRowEnd = null;
                    if (colShiftStart != null && TryParseExcelTime(worksheet.Cell(row, colShiftStart.Value), out var rs))
                        parsedRowStart = rs;
                    if (colShiftEnd != null && TryParseExcelTime(worksheet.Cell(row, colShiftEnd.Value), out var re))
                        parsedRowEnd = re;

                    // Find matching shift by Id/Name OR by exact StartTime & EndTime (auto-create only if not found)
                    var resolvedShift = await ResolveOrCreateShiftByWindowAsync(conn, allShifts, cleanShiftVal, parsedRowStart, parsedRowEnd, autoCreateIfMissing: true);
                    int? targetShiftId = resolvedShift.ShiftId;

                    if (!targetShiftId.HasValue)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على شيفت باسم أو توقيت '{cleanShiftVal}' (كود الموظف: {cleanUserCode}).");
                        continue;
                    }

                    var userRows = (await conn.QueryAsync<dynamic>(@"
                        SELECT Id, ShiftId 
                        FROM AspNetUsers 
                        WHERE LTRIM(RTRIM(UserCode)) = @Code 
                           OR (TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT) AND @Code NOT LIKE '%[^0-9]%')",
                        new { Code = cleanUserCode })).ToList();

                    if (userRows.Count == 0)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على موظف بالكود '{cleanUserCode}'.");
                        continue;
                    }

                    bool anyUpdated = false;
                    string adminName = User.Identity?.Name ?? "Admin";

                    foreach (var u in userRows)
                    {
                        string userId = (string)u.Id;
                        int? currentShiftId = u.ShiftId != null ? (int?)u.ShiftId : null;

                        if (currentShiftId != targetShiftId.Value)
                        {
                            await conn.ExecuteAsync(@"
                                UPDATE AspNetUsers 
                                SET ShiftId = @ShiftId,
                                    UpdatedAt = GETDATE(),
                                    UpdatedBy = @AdminName
                                WHERE Id = @UserId", 
                                new { ShiftId = targetShiftId.Value, AdminName = adminName, UserId = userId });
                            anyUpdated = true;
                        }
                    }

                    if (anyUpdated) successCount++;
                    else skippedCount++;
                }

                var msg = $"تم تحديث شيفت {successCount} موظف بنجاح.";
                if (skippedCount > 0)
                {
                    msg += $" (تم تخطي {skippedCount} لأنهم مسجلين بالفعل بنفس الشيفت)";
                }

                return Json(new
                {
                    success = true,
                    updatedCount = successCount,
                    skippedCount = skippedCount,
                    errors = errorLines,
                    message = msg
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملف الإكسيل: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadDepartmentUpdateTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Department Update Template");

                // Headers: UserCode + DepartmentCode
                worksheet.Cell(1, 1).Value = "UserCode";
                worksheet.Cell(1, 2).Value = "DepartmentCode";

                var headerRange = worksheet.Range("A1:B1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0284c7"); // Sky 600
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                // Sample rows with real system department codes (e.g. CC, HR, QA, MC, APP)
                worksheet.Cell(2, 1).Value = "1348";
                worksheet.Cell(2, 2).Value = "CC";
                worksheet.Cell(3, 1).Value = "1457";
                worksheet.Cell(3, 2).Value = "HR";
                worksheet.Cell(4, 1).Value = "1001";
                worksheet.Cell(4, 2).Value = "QA";
                worksheet.Cell(5, 1).Value = "1002";
                worksheet.Cell(5, 2).Value = "MC";
                worksheet.Cell(6, 1).Value = "1003";
                worksheet.Cell(6, 2).Value = "APP";

                for (int row = 2; row <= 20; row++)
                {
                    for (int col = 1; col <= 2; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                }

                worksheet.Column(1).Width = 24;
                worksheet.Column(2).Width = 26;

                // Guide Sheet: List of active system departments
                using var conn = new SqlConnection(_connectionString);
                var allDepts = (await conn.QueryAsync<DepartmentDto>(@"
                    SELECT d.Id, d.Name, d.Code, d.Description,
                           (SELECT COUNT(1) FROM AspNetUsers u WHERE u.DepartmentId = d.Id) AS AssignedPersonnelCount
                    FROM dbo.Departments d
                    WHERE d.IsActive = 1
                    ORDER BY d.Name ASC")).ToList();

                var guideSheet = workbook.Worksheets.Add("Active Departments Guide");
                guideSheet.Cell(1, 1).Value = "DepartmentCode (كود القسم - المستخدم في التحديث)";
                guideSheet.Cell(1, 2).Value = "DepartmentName (اسم القسم)";
                guideSheet.Cell(1, 3).Value = "Description (الوصف)";
                guideSheet.Cell(1, 4).Value = "Assigned Personnel (الموظفين)";

                var guideHeader = guideSheet.Range("A1:D1");
                guideHeader.Style.Font.Bold = true;
                guideHeader.Style.Font.FontColor = XLColor.White;
                guideHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#0369a1"); // Sky 700
                guideHeader.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                int gRow = 2;
                foreach (var d in allDepts)
                {
                    guideSheet.Cell(gRow, 1).Value = d.Code ?? "";
                    guideSheet.Cell(gRow, 2).Value = d.Name;
                    guideSheet.Cell(gRow, 3).Value = d.Description ?? "";
                    guideSheet.Cell(gRow, 4).Value = d.AssignedPersonnelCount;

                    for (int c = 1; c <= 4; c++)
                    {
                        guideSheet.Cell(gRow, c).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        guideSheet.Cell(gRow, c).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                    gRow++;
                }

                guideSheet.Column(1).Width = 32;
                guideSheet.Column(2).Width = 32;
                guideSheet.Column(3).Width = 35;
                guideSheet.Column(4).Width = 22;

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Department_Update_Template.xlsx");
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportDepartmentUpdatesFromExcel(IFormFile departmentExcelFile)
        {
            if (departmentExcelFile == null || departmentExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "يرجى اختيار ملف إكسيل (.xlsx أو .xls)." });
            }

            var ext = Path.GetExtension(departmentExcelFile.FileName);
            if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "صيغة الملف غير مدعومة. يرجى رفع ملف إكسيل بصيغة .xlsx." });
            }

            var successCount = 0;
            var skippedCount = 0;
            var errorLines = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await departmentExcelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return Json(new { success = false, message = "ملف الإكسيل لا يحتوي على أي صفحات عمل." });
                }

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                for (int r = 1; r <= 5; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val))
                        {
                            headers[val] = col;
                        }
                    }

                    if (headers.ContainsKey("كود الموظف") || headers.ContainsKey("UserCode") ||
                        headers.ContainsKey("Code") || headers.ContainsKey("كود") ||
                        headers.ContainsKey("EmployeeCode") || headers.ContainsKey("Department") ||
                        headers.ContainsKey("القسم") || headers.ContainsKey("اسم القسم") ||
                        headers.ContainsKey("كود القسم") || headers.ContainsKey("DepartmentName") ||
                        headers.ContainsKey("DepartmentCode"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                int? colUserCode = GetCol("UserCode", "User Code", "User_Code", "كود الموظف", "Code", "كود", "EmployeeCode", "كود المستخدم");
                int? colDept = GetCol("DepartmentCode", "Department_Code", "Department Code", "DeptCode", "كود القسم", "رمز القسم", "اسم أو كود القسم", "Department", "DepartmentName", "القسم", "اسم القسم", "Dept", "DeptName");

                var missingColumns = new List<string>();
                if (colUserCode == null) missingColumns.Add("UserCode (كود الموظف)");
                if (colDept == null) missingColumns.Add("DepartmentCode (كود القسم)");

                if (missingColumns.Any())
                {
                    var missingStr = string.Join(", ", missingColumns);
                    return Json(new
                    {
                        success = false,
                        message = $"الملف المرفوع تنقصه الأعمدة التالية أو لم يتم التعرف عليها: <br/><strong class='text-rose-600'>{missingStr}</strong>.<br/><br/>الأعمدة المطلوبة:<br/>1. <b>UserCode</b> (كود الموظف)<br/>2. <b>DepartmentCode</b> (كود القسم مثل CC أو HR أو QA)"
                    });
                }

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var allDepts = (await conn.QueryAsync<DepartmentDto>(
                    "SELECT Id, Name, Code, Description FROM dbo.Departments")).ToList();

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var cellCode = worksheet.Cell(row, colUserCode.Value);
                    string? rawUserCode = null;
                    if (cellCode.DataType == XLDataType.Number)
                    {
                        rawUserCode = ((long)cellCode.GetDouble()).ToString();
                    }
                    else
                    {
                        rawUserCode = cellCode.Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(rawUserCode) && double.TryParse(rawUserCode, out var dCode))
                        {
                            rawUserCode = ((long)dCode).ToString();
                        }
                    }

                    var cellDept = worksheet.Cell(row, colDept.Value);
                    string? rawDeptVal = null;
                    if (cellDept.DataType == XLDataType.Number)
                    {
                        rawDeptVal = ((long)cellDept.GetDouble()).ToString();
                    }
                    else
                    {
                        rawDeptVal = cellDept.Value.ToString()?.Trim();
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode) && string.IsNullOrWhiteSpace(rawDeptVal))
                    {
                        continue; // Empty row
                    }

                    if (string.IsNullOrWhiteSpace(rawUserCode))
                    {
                        errorLines.Add($"السطر {row}: كود الموظف فارغ.");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(rawDeptVal))
                    {
                        errorLines.Add($"السطر {row}: اسم أو كود القسم فارغ للموظف صاحب الكود '{rawUserCode}'.");
                        continue;
                    }

                    string cleanUserCode = rawUserCode.Trim();
                    string cleanDeptVal = rawDeptVal.Trim();

                    int? targetDeptId = null;
                    if (int.TryParse(cleanDeptVal, out var parsedDeptId))
                    {
                        var matchById = allDepts.FirstOrDefault(d => d.Id == parsedDeptId);
                        if (matchById != null) targetDeptId = matchById.Id;
                    }

                    if (!targetDeptId.HasValue)
                    {
                        var matchByCode = allDepts.FirstOrDefault(d =>
                            !string.IsNullOrEmpty(d.Code) && string.Equals(d.Code.Trim(), cleanDeptVal, StringComparison.OrdinalIgnoreCase));
                        if (matchByCode != null)
                        {
                            targetDeptId = matchByCode.Id;
                        }
                    }

                    if (!targetDeptId.HasValue)
                    {
                        var matchByName = allDepts.FirstOrDefault(d =>
                            string.Equals(d.Name?.Trim(), cleanDeptVal, StringComparison.OrdinalIgnoreCase));
                        if (matchByName != null)
                        {
                            targetDeptId = matchByName.Id;
                        }
                        else
                        {
                            var fuzzyMatch = allDepts.FirstOrDefault(d =>
                                (d.Name != null && d.Name.ToLower().Contains(cleanDeptVal.ToLower())) ||
                                (d.Name != null && cleanDeptVal.ToLower().Contains(d.Name.ToLower())));
                            if (fuzzyMatch != null) targetDeptId = fuzzyMatch.Id;
                        }
                    }

                    if (!targetDeptId.HasValue)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على قسم باسم أو كود '{cleanDeptVal}' (كود الموظف: {cleanUserCode}).");
                        continue;
                    }

                    var userRows = (await conn.QueryAsync<dynamic>(@"
                        SELECT Id, DepartmentId 
                        FROM AspNetUsers 
                        WHERE LTRIM(RTRIM(UserCode)) = @Code 
                           OR (TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT) AND @Code NOT LIKE '%[^0-9]%')",
                        new { Code = cleanUserCode })).ToList();

                    if (userRows.Count == 0)
                    {
                        errorLines.Add($"السطر {row}: لم يتم العثور على موظف بالكود '{cleanUserCode}'.");
                        continue;
                    }

                    bool anyUpdated = false;
                    string adminName = User.Identity?.Name ?? "Admin";

                    foreach (var u in userRows)
                    {
                        string userId = (string)u.Id;
                        int? currentDeptId = u.DepartmentId != null ? (int?)u.DepartmentId : null;

                        if (currentDeptId != targetDeptId.Value)
                        {
                            await conn.ExecuteAsync(@"
                                UPDATE AspNetUsers 
                                SET DepartmentId = @DepartmentId,
                                    UpdatedAt = GETDATE(),
                                    UpdatedBy = @AdminName
                                WHERE Id = @UserId",
                                new { DepartmentId = targetDeptId.Value, AdminName = adminName, UserId = userId });
                            anyUpdated = true;
                        }
                    }

                    if (anyUpdated) successCount++;
                    else skippedCount++;
                }

                var msg = $"تم تحديث قسم {successCount} موظف بنجاح.";
                if (skippedCount > 0)
                {
                    msg += $" (تم تخطي {skippedCount} لأنهم مسجلين بالفعل بنفس القسم)";
                }

                return Json(new
                {
                    success = true,
                    updatedCount = successCount,
                    skippedCount = skippedCount,
                    errors = errorLines,
                    message = msg
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملف الإكسيل: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Departments()
        {
            using var conn = new SqlConnection(_connectionString);
            var sql = @"
                SELECT 
                    d.Id, 
                    d.Name, 
                    d.Code,
                    d.Description,
                    d.IsActive,
                    d.CreatedAt,
                    d.CreatedBy,
                    (SELECT COUNT(1) FROM AspNetUsers u WHERE u.DepartmentId = d.Id) AS AssignedPersonnelCount
                FROM dbo.Departments d
                ORDER BY d.Name ASC";
            var depts = (await conn.QueryAsync<DepartmentDto>(sql)).ToList();
            return View(depts);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveDepartment(int id, string name, string code, string? description)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Json(new { success = false, message = "اسم القسم مطلوب." });
            }

            string cleanName = name.Trim();
            string cleanCode = (code ?? "").Trim().ToUpper();

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var existingByName = await conn.QueryFirstOrDefaultAsync<int?>(
                "SELECT Id FROM dbo.Departments WHERE LOWER(Name) = LOWER(@Name) AND Id != @Id",
                new { Name = cleanName, Id = id });

            if (existingByName.HasValue)
            {
                return Json(new { success = false, message = $"يوجد قسم مسجل مسبقاً بنفس الاسم '{cleanName}'." });
            }

            if (!string.IsNullOrEmpty(cleanCode))
            {
                var existingByCode = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT Id FROM dbo.Departments WHERE UPPER(Code) = @Code AND Id != @Id",
                    new { Code = cleanCode, Id = id });

                if (existingByCode.HasValue)
                {
                    return Json(new { success = false, message = $"كود القسم '{cleanCode}' مسجل مسبقاً لقسم آخر." });
                }
            }

            string adminName = User.Identity?.Name ?? "Admin";

            if (id > 0)
            {
                await conn.ExecuteAsync(@"
                    UPDATE dbo.Departments 
                    SET Name = @Name, Code = @Code, Description = @Description
                    WHERE Id = @Id",
                    new { Name = cleanName, Code = cleanCode, Description = description?.Trim(), Id = id });

                return Json(new { success = true, message = "تم تعديل بيانات القسم بنجاح." });
            }
            else
            {
                await conn.ExecuteAsync(@"
                    INSERT INTO dbo.Departments (Name, Code, Description, IsActive, CreatedAt, CreatedBy)
                    VALUES (@Name, @Code, @Description, 1, GETDATE(), @AdminName)",
                    new { Name = cleanName, Code = cleanCode, Description = description?.Trim(), AdminName = adminName });

                return Json(new { success = true, message = "تمت إضافة القسم الجديد بنجاح." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteDepartment(int id)
        {
            if (id <= 0)
            {
                return Json(new { success = false, message = "معرف القسم غير صالح." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var assignedCount = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM AspNetUsers WHERE DepartmentId = @Id", new { Id = id });

            if (assignedCount > 0)
            {
                return Json(new { 
                    success = false, 
                    message = $"لا يمكن حذف هذا القسم لأن هناك {assignedCount} موظف مسجلين عليه حالياً. يرجى نقلهم لقسم آخر أولاً." 
                });
            }

            await conn.ExecuteAsync("DELETE FROM dbo.Departments WHERE Id = @Id", new { Id = id });

            return Json(new { success = true, message = "تم حذف القسم بنجاح." });
        }

        [HttpGet]
        public async Task<IActionResult> GetDepartmentPersonnel(int id)
        {
            if (id <= 0)
            {
                return Json(new { success = false, message = "معرف القسم غير صالح." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var dept = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT Id, Name, Code, Description FROM dbo.Departments WHERE Id = @Id", new { Id = id });

                if (dept == null)
                {
                    return Json(new { success = false, message = "القسم غير موجود." });
                }

                var personnel = (await conn.QueryAsync<dynamic>(@"
                    SELECT 
                        u.Id,
                        u.FullName,
                        u.UserName,
                        u.Email,
                        u.PhoneNumber,
                        u.UserCode,
                        u.IsActive,
                        u.CreatedAt,
                        b.BranchName,
                        s.ShiftName,
                        r.Name AS RoleName
                    FROM dbo.AspNetUsers u
                    LEFT JOIN dbo.Branches b ON u.BranchId = b.Id
                    LEFT JOIN dbo.Shifts s ON u.ShiftId = s.Id
                    LEFT JOIN dbo.AspNetUserRoles ur ON u.Id = ur.UserId
                    LEFT JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id
                    WHERE u.DepartmentId = @Id
                    ORDER BY u.FullName ASC", new { Id = id })).ToList();

                var list = personnel.Select(p => new
                {
                    id = (string)(p.Id?.ToString() ?? ""),
                    fullName = (string)(p.FullName ?? p.UserName ?? "Unknown"),
                    userName = (string)(p.UserName ?? ""),
                    email = (string)(p.Email ?? "--"),
                    phoneNumber = (string)(p.PhoneNumber ?? "--"),
                    userCode = (string)(p.UserCode ?? "--"),
                    branchName = (string)(p.BranchName ?? "Unassigned"),
                    shiftName = (string)(p.ShiftName ?? "Unassigned"),
                    roleName = (string)(p.RoleName ?? "Trainee"),
                    isActive = (bool)(p.IsActive ?? true),
                    createdAt = p.CreatedAt != null ? ((DateTime)p.CreatedAt).ToString("yyyy-MM-dd") : "--"
                }).ToList();

                return Json(new
                {
                    success = true,
                    departmentId = (int)dept.Id,
                    departmentName = (string)dept.Name,
                    departmentCode = (string)(dept.Code ?? ""),
                    count = list.Count,
                    personnel = list
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء جلب الموظفين: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> ExportDepartmentPersonnelToExcel(int id)
        {
            if (id <= 0)
            {
                return BadRequest("Invalid department ID.");
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var dept = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT Id, Name, Code, Description FROM dbo.Departments WHERE Id = @Id", new { Id = id });

            if (dept == null)
            {
                return NotFound("Department not found.");
            }

            string deptName = (string)dept.Name;
            string deptCode = (string)(dept.Code ?? "");

            var personnel = (await conn.QueryAsync<dynamic>(@"
                SELECT 
                    u.Id,
                    u.FullName,
                    u.UserName,
                    u.Email,
                    u.PhoneNumber,
                    u.UserCode,
                    u.IsActive,
                    u.CreatedAt,
                    b.BranchName,
                    s.ShiftName,
                    r.Name AS RoleName
                FROM dbo.AspNetUsers u
                LEFT JOIN dbo.Branches b ON u.BranchId = b.Id
                LEFT JOIN dbo.Shifts s ON u.ShiftId = s.Id
                LEFT JOIN dbo.AspNetUserRoles ur ON u.Id = ur.UserId
                LEFT JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id
                WHERE u.DepartmentId = @Id
                ORDER BY u.FullName ASC", new { Id = id })).ToList();

            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Assigned Personnel");
                worksheet.RightToLeft = false;

                // Title Banner
                worksheet.Cell(1, 1).Value = $"DEPARTMENT PERSONNEL ROSTER - {deptName.ToUpper()} ({(string.IsNullOrEmpty(deptCode) ? "N/A" : deptCode)})";
                var titleRange = worksheet.Range(1, 1, 1, 9);
                titleRange.Merge();
                titleRange.Style.Font.Bold = true;
                titleRange.Style.Font.FontSize = 14;
                titleRange.Style.Font.FontColor = XLColor.White;
                titleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0284c7"); // Sky-600
                titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                worksheet.Row(1).Height = 28;

                // Subtitle Info
                worksheet.Cell(2, 1).Value = $"Generated on: {DateTime.Now:yyyy-MM-dd hh:mm tt} | Total Assigned Personnel: {personnel.Count}";
                var subRange = worksheet.Range(2, 1, 2, 9);
                subRange.Merge();
                subRange.Style.Font.Italic = true;
                subRange.Style.Font.FontSize = 10;
                subRange.Style.Font.FontColor = XLColor.FromHtml("#475569");
                subRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#f1f5f9");
                subRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                worksheet.Row(2).Height = 20;

                // Table Headers
                string[] headers = new[]
                {
                    "#",
                    "User Code",
                    "Full Name",
                    "Email Address",
                    "Phone Number",
                    "Branch",
                    "Shift",
                    "Role / Authority",
                    "Status"
                };

                int headerRow = 4;
                worksheet.Row(headerRow).Height = 24;
                for (int c = 0; c < headers.Length; c++)
                {
                    var cell = worksheet.Cell(headerRow, c + 1);
                    cell.Value = headers[c];
                    cell.Style.Font.Bold = true;
                    cell.Style.Font.FontSize = 11;
                    cell.Style.Font.FontColor = XLColor.White;
                    cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a"); // Slate-900
                    cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#334155");
                }

                // Data Rows
                int curRow = 5;
                int seq = 1;
                foreach (var p in personnel)
                {
                    worksheet.Row(curRow).Height = 20;
                    var rowBg = (seq % 2 == 0) ? XLColor.FromHtml("#f8fafc") : XLColor.White;

                    worksheet.Cell(curRow, 1).Value = seq;
                    worksheet.Cell(curRow, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    worksheet.Cell(curRow, 2).Value = (string)(p.UserCode ?? "--");
                    worksheet.Cell(curRow, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    worksheet.Cell(curRow, 2).Style.Font.Bold = true;

                    worksheet.Cell(curRow, 3).Value = (string)(p.FullName ?? p.UserName ?? "Unknown");
                    worksheet.Cell(curRow, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;

                    worksheet.Cell(curRow, 4).Value = (string)(p.Email ?? "--");
                    worksheet.Cell(curRow, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;

                    worksheet.Cell(curRow, 5).Value = (string)(p.PhoneNumber ?? "--");
                    worksheet.Cell(curRow, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    worksheet.Cell(curRow, 6).Value = (string)(p.BranchName ?? "Unassigned");
                    worksheet.Cell(curRow, 6).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    worksheet.Cell(curRow, 7).Value = (string)(p.ShiftName ?? "Unassigned");
                    worksheet.Cell(curRow, 7).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    worksheet.Cell(curRow, 8).Value = (string)(p.RoleName ?? "Trainee");
                    worksheet.Cell(curRow, 8).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    bool isActive = (bool)(p.IsActive ?? true);
                    worksheet.Cell(curRow, 9).Value = isActive ? "Active" : "Inactive";
                    worksheet.Cell(curRow, 9).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    worksheet.Cell(curRow, 9).Style.Font.FontColor = isActive ? XLColor.FromHtml("#15803d") : XLColor.FromHtml("#991b1b");
                    worksheet.Cell(curRow, 9).Style.Font.Bold = true;

                    for (int col = 1; col <= 9; col++)
                    {
                        var cell = worksheet.Cell(curRow, col);
                        cell.Style.Fill.BackgroundColor = rowBg;
                        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#e2e8f0");
                        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    }

                    curRow++;
                    seq++;
                }

                // Adjust Column Widths
                worksheet.Column(1).Width = 6;   // #
                worksheet.Column(2).Width = 15;  // User Code
                worksheet.Column(3).Width = 32;  // Full Name
                worksheet.Column(4).Width = 30;  // Email
                worksheet.Column(5).Width = 18;  // Phone
                worksheet.Column(6).Width = 20;  // Branch
                worksheet.Column(7).Width = 20;  // Shift
                worksheet.Column(8).Width = 18;  // Role
                worksheet.Column(9).Width = 14;  // Status

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    string safeCode = string.IsNullOrWhiteSpace(deptCode) ? "DEPT" : System.Text.RegularExpressions.Regex.Replace(deptCode, @"[^\w\.-]", "_");
                    string fileName = $"{safeCode}_Personnel_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
                }
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetTraineeDetailsByCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return Json(new { exists = false });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var user = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT u.Id, u.FullName, u.UserName, u.Email, u.PhoneNumber, r.Name AS RoleName, b.BranchName
                    FROM AspNetUsers u
                    LEFT JOIN AspNetUserRoles ur ON u.Id = ur.UserId
                    LEFT JOIN AspNetRoles r ON ur.RoleId = r.Id
                    LEFT JOIN Branches b ON u.BranchId = b.Id
                    WHERE u.UserCode = @Code", new { Code = code.Trim() });

                if (user != null)
                {
                    string nameVal = user.FullName;
                    if (string.IsNullOrWhiteSpace(nameVal))
                    {
                        nameVal = user.UserName;
                    }

                    return Json(new { 
                        exists = true, 
                        fullName = nameVal ?? "", 
                        email = user.Email ?? "", 
                        phone = user.PhoneNumber ?? "", 
                        jobTitle = user.RoleName ?? "Trainee",
                        branchName = user.BranchName ?? ""
                    });
                }
            }
            catch { /* fallback */ }

            return Json(new { exists = false });
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddCompanyTraineeManually(int companyId, string fullName, string userCode, string jobTitle, string branchName, string email, string phone)
        {
            if (companyId <= 0)
            {
                return Json(new { success = false, message = "Invalid Company selected." });
            }
            if (string.IsNullOrWhiteSpace(userCode))
            {
                return Json(new { success = false, message = "User Code is required." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);

                // 1. Ensure Table Exists
                var initSql = @"
                    IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'CompanyTrainees')
                    BEGIN
                        CREATE TABLE CompanyTrainees (
                            Id INT IDENTITY(1,1) PRIMARY KEY,
                            CompanyId INT NOT NULL,
                            FullName NVARCHAR(255) NOT NULL,
                            UserCode NVARCHAR(50),
                            JobTitle NVARCHAR(100),
                            BranchName NVARCHAR(100),
                            Email NVARCHAR(255),
                            Phone NVARCHAR(50),
                            CreatedAt DATETIME DEFAULT GETDATE()
                        );
                    END
                ";
                await conn.ExecuteAsync(initSql);

                // 2. Check if user already exists
                var existingId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT Id FROM CompanyTrainees WHERE CompanyId = @CompanyId AND UserCode = @UserCode",
                    new { CompanyId = companyId, UserCode = userCode.Trim() }
                );

                string finalMessage = "";

                if (existingId.HasValue)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE CompanyTrainees 
                        SET FullName = @FullName, JobTitle = @JobTitle, BranchName = @BranchName, Email = @Email, Phone = @Phone 
                        WHERE Id = @Id",
                        new { Id = existingId.Value, FullName = fullName.Trim(), JobTitle = jobTitle?.Trim(), BranchName = branchName?.Trim(), Email = email?.Trim(), Phone = phone?.Trim() });
                    finalMessage = $"Existing trainee '{fullName}' updated successfully.";
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO CompanyTrainees (CompanyId, FullName, UserCode, JobTitle, BranchName, Email, Phone) 
                        VALUES (@CompanyId, @FullName, @UserCode, @JobTitle, @BranchName, @Email, @Phone)",
                        new { CompanyId = companyId, FullName = string.IsNullOrWhiteSpace(fullName) ? userCode.Trim() : fullName.Trim(), UserCode = userCode.Trim(), JobTitle = jobTitle?.Trim(), BranchName = branchName?.Trim(), Email = email?.Trim(), Phone = phone?.Trim() });
                    finalMessage = $"Added new trainee '{fullName}' successfully.";
                }

                return Json(new { success = true, message = finalMessage });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> DownloadBranchesTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Branches");

                // Headers
                worksheet.Cell(1, 1).Value = "BranchId";
                worksheet.Cell(1, 2).Value = "BranchName";
                worksheet.Cell(1, 3).Value = "City";
                worksheet.Cell(1, 4).Value = "BranchCode";

                var headerRange = worksheet.Range("A1:D1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0f172a"); // Slate 900
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                var allBranches = (await _examService.GetAllBranchesAsync())
                    .OrderBy(b => b.City)
                    .ThenBy(b => b.BranchName)
                    .ToList();

                int row = 2;
                foreach (var b in allBranches)
                {
                    worksheet.Cell(row, 1).Value = b.Id;
                    worksheet.Cell(row, 2).Value = b.BranchName ?? "";
                    worksheet.Cell(row, 3).Value = b.City ?? "";
                    worksheet.Cell(row, 4).Value = b.BranchCode ?? "";

                    for (int col = 1; col <= 4; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                    row++;
                }

                worksheet.Column(1).Width = 15; // BranchId
                worksheet.Column(2).Width = 35; // BranchName
                worksheet.Column(3).Width = 25; // City
                worksheet.Column(4).Width = 20; // BranchCode

                // Instructions Sheet
                var instructionsSheet = workbook.Worksheets.Add("تعليمات الاستخدام");
                instructionsSheet.Cell(1, 1).Value = "دليل استخدام وتحديث الفروع والمدن بالإكسيل";
                instructionsSheet.Cell(1, 1).Style.Font.Bold = true;
                instructionsSheet.Cell(1, 1).Style.Font.FontSize = 14;

                instructionsSheet.Cell(3, 1).Value = "1. يحتوي هذا الملف على جميع الفروع الحالية المسجلة بالنظام ومصنفة حسب المدينة.";
                instructionsSheet.Cell(4, 1).Value = "2. يمكنك تعديل (اسم الفرع - BranchName) أو (المدينة/المجموعة - City) أو (كود الفرع - BranchCode).";
                instructionsSheet.Cell(5, 1).Value = "3. العمود الأول (BranchId) هو الرقم التعريفي للفرع، لا تقم بتغييره لتحديث الفرع الحالي بدقة.";
                instructionsSheet.Cell(6, 1).Value = "4. لإضافة فرع جديد، يمكنك كتابة سطر جديد وترك BranchId فارغاً، وكتابة الاسم والمدينة والكود.";
                instructionsSheet.Cell(7, 1).Value = "5. بعد الانتهاء، قم بحفظ الملف ورفعه من خلال زر (Import from Excel).";

                instructionsSheet.Column(1).Width = 75;

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Branches_Management_Template.xlsx");
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportBranchesFromExcel(IFormFile branchesExcelFile)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "edit") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "create"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (branchesExcelFile == null || branchesExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "يرجى اختيار ملف إكسيل (.xlsx أو .xls)." });
            }

            var ext = Path.GetExtension(branchesExcelFile.FileName);
            if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "صيغة الملف غير مدعومة. يرجى رفع ملف إكسيل بصيغة .xlsx." });
            }

            int updatedCount = 0;
            int createdCount = 0;
            int skippedCount = 0;
            var errorLines = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await branchesExcelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return Json(new { success = false, message = "ملف الإكسيل لا يحتوي على صفحات عمل." });
                }

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                int headerRow = 1;

                for (int r = 1; r <= 5; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val))
                        {
                            headers[val] = col;
                        }
                    }

                    if (headers.ContainsKey("BranchName") || headers.ContainsKey("BranchCode") || 
                        headers.ContainsKey("BranchId") || headers.ContainsKey("Id") || 
                        headers.ContainsKey("اسم الفرع") || headers.ContainsKey("كود الفرع") || 
                        headers.ContainsKey("الفرع") || headers.ContainsKey("Branch"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    // 1. Exact match
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    // 2. Normalized match
                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                var colId = GetCol("BranchId", "Id", "معرف الفرع", "رقم الفرع", "Branch_Id");
                var colName = GetCol("BranchName", "Branch Name", "Name", "اسم الفرع", "الفرع", "اسم فرع", "Branch");
                var colCity = GetCol("City", "المدينة", "المنطقة", "المحافظة", "المجموعة", "BranchCity");
                var colCode = GetCol("BranchCode", "Branch Code", "Code", "كود الفرع", "كود", "رمز الفرع", "Branch_Code");
                var colNewName = GetCol("NewBranchName", "New Branch Name", "NewName", "اسم الفرع الجديد", "الاسم الجديد");
                var colNewCode = GetCol("NewBranchCode", "New Branch Code", "NewCode", "كود الفرع الجديد", "الكود الجديد");

                if (colName == null && colCode == null && colId == null && colCity == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = "الملف المرفوع يجب أن يحتوي على عمود (اسم الفرع - BranchName) أو (المدينة - City) أو (كود الفرع - BranchCode) على الأقل."
                    });
                }

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                // Load current branches
                var existingBranches = (await conn.QueryAsync<(int Id, string BranchName, string BranchCode, string City)>(
                    "SELECT Id, BranchName, BranchCode, ISNULL(City, '') AS City FROM Branches")).ToList();

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    // Read Id if present
                    int? rowId = null;
                    if (colId != null)
                    {
                        var cellId = worksheet.Cell(row, colId.Value);
                        if (cellId.DataType == XLDataType.Number)
                        {
                            rowId = (int)cellId.GetDouble();
                        }
                        else
                        {
                            var idStr = cellId.Value.ToString()?.Trim();
                            if (int.TryParse(idStr, out var parsedId)) rowId = parsedId;
                        }
                    }

                    // Read Name
                    string rawName = null;
                    if (colName != null)
                    {
                        rawName = worksheet.Cell(row, colName.Value).Value.ToString()?.Trim();
                    }

                    // Read City if present
                    string rawCity = null;
                    if (colCity != null)
                    {
                        rawCity = worksheet.Cell(row, colCity.Value).Value.ToString()?.Trim();
                    }

                    // Read Code
                    string rawCode = null;
                    if (colCode != null)
                    {
                        var cellC = worksheet.Cell(row, colCode.Value);
                        if (cellC.DataType == XLDataType.Number)
                            rawCode = ((long)cellC.GetDouble()).ToString();
                        else
                            rawCode = cellC.Value.ToString()?.Trim();
                    }

                    // Read NewName if present
                    string rawNewName = null;
                    if (colNewName != null)
                    {
                        rawNewName = worksheet.Cell(row, colNewName.Value).Value.ToString()?.Trim();
                    }

                    // Read NewCode if present
                    string rawNewCode = null;
                    if (colNewCode != null)
                    {
                        var cellNC = worksheet.Cell(row, colNewCode.Value);
                        if (cellNC.DataType == XLDataType.Number)
                            rawNewCode = ((long)cellNC.GetDouble()).ToString();
                        else
                            rawNewCode = cellNC.Value.ToString()?.Trim();
                    }

                    if (string.IsNullOrWhiteSpace(rawName) && string.IsNullOrWhiteSpace(rawCode) && string.IsNullOrWhiteSpace(rawCity) && !rowId.HasValue)
                    {
                        continue; // Empty row
                    }

                    // Determine target branch
                    (int Id, string BranchName, string BranchCode, string City)? targetBranch = null;

                    // 1. By ID
                    if (rowId.HasValue && rowId.Value > 0)
                    {
                        var found = existingBranches.FirstOrDefault(b => b.Id == rowId.Value);
                        if (found.Id > 0) targetBranch = found;
                    }

                    // 2. By Code if not matched by ID
                    if (!targetBranch.HasValue && !string.IsNullOrWhiteSpace(rawCode))
                    {
                        var found = existingBranches.FirstOrDefault(b => !string.IsNullOrEmpty(b.BranchCode) && string.Equals(b.BranchCode.Trim(), rawCode.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (found.Id > 0) targetBranch = found;
                    }

                    // 3. By Name if not matched
                    if (!targetBranch.HasValue && !string.IsNullOrWhiteSpace(rawName))
                    {
                        var found = existingBranches.FirstOrDefault(b => !string.IsNullOrEmpty(b.BranchName) && string.Equals(b.BranchName.Trim(), rawName.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (found.Id > 0) targetBranch = found;
                    }

                    // Final target names/codes to update
                    string finalName = !string.IsNullOrWhiteSpace(rawNewName) ? rawNewName : rawName;
                    string finalCode = !string.IsNullOrWhiteSpace(rawNewCode) ? rawNewCode : rawCode;

                    if (targetBranch.HasValue)
                    {
                        var t = targetBranch.Value;
                        string currentDbName = t.BranchName ?? "";
                        string currentDbCode = t.BranchCode ?? "";
                        string currentDbCity = t.City ?? "";

                        if (string.IsNullOrWhiteSpace(finalName)) finalName = currentDbName;
                        if (string.IsNullOrWhiteSpace(finalCode) && colCode == null && colNewCode == null) finalCode = currentDbCode;
                        string finalCity = colCity != null ? (rawCity ?? "") : currentDbCity;

                        bool nameChanged = !string.Equals(currentDbName, finalName, StringComparison.Ordinal);
                        bool codeChanged = !string.Equals(currentDbCode, finalCode, StringComparison.Ordinal);
                        bool cityChanged = colCity != null && !string.Equals(currentDbCity, finalCity, StringComparison.Ordinal);

                        if (!nameChanged && !codeChanged && !cityChanged)
                        {
                            skippedCount++;
                            continue; // Nothing to change
                        }

                        if (nameChanged)
                        {
                            var dup = existingBranches.Any(b => b.Id != t.Id && string.Equals(b.BranchName?.Trim(), finalName.Trim(), StringComparison.OrdinalIgnoreCase));
                            if (dup)
                            {
                                errorLines.Add($"السطر {row}: تعذر تعديل الفرع '{currentDbName}'، يوجد فرع آخر مسجل بنفس الاسم '{finalName}'.");
                                continue;
                            }
                        }

                        await conn.ExecuteAsync("UPDATE Branches SET BranchName = @Name, BranchCode = @Code, City = @City WHERE Id = @Id",
                            new { Name = finalName.Trim(), Code = finalCode?.Trim(), City = string.IsNullOrWhiteSpace(finalCity) ? null : finalCity.Trim(), Id = t.Id });

                        if (nameChanged)
                        {
                            await conn.ExecuteAsync("UPDATE CompanyTrainees SET BranchName = @NewName WHERE BranchName = @OldName",
                                new { NewName = finalName.Trim(), OldName = currentDbName });
                        }

                        existingBranches.Remove(t);
                        existingBranches.Add((t.Id, finalName.Trim(), finalCode?.Trim() ?? "", finalCity?.Trim() ?? ""));

                        updatedCount++;
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(finalName))
                        {
                            var dup = existingBranches.Any(b => string.Equals(b.BranchName?.Trim(), finalName.Trim(), StringComparison.OrdinalIgnoreCase));
                            if (dup)
                            {
                                errorLines.Add($"السطر {row}: يوجد فرع مسجل مسبقاً بنفس الاسم '{finalName}'.");
                                continue;
                            }

                            var newId = await conn.QuerySingleAsync<int>(@"
                                INSERT INTO Branches (BranchName, BranchCode, City, IsActive) 
                                VALUES (@Name, @Code, @City, 1);
                                SELECT CAST(SCOPE_IDENTITY() as int);",
                                new { Name = finalName.Trim(), Code = finalCode?.Trim(), City = string.IsNullOrWhiteSpace(rawCity) ? null : rawCity.Trim() });

                            existingBranches.Add((newId, finalName.Trim(), finalCode?.Trim() ?? "", rawCity?.Trim() ?? ""));
                            createdCount++;
                        }
                        else
                        {
                            errorLines.Add($"السطر {row}: لم يتم التعرف على الفرع، واسم الفرع فارغ.");
                        }
                    }
                }

                var messageParts = new List<string>();
                if (updatedCount > 0) messageParts.Add($"تم تحديث بيانات {updatedCount} فرع");
                if (createdCount > 0) messageParts.Add($"تم إضافة {createdCount} فرع جديد");
                if (skippedCount > 0) messageParts.Add($"تم تخطي {skippedCount} فرع (بدون تغييرات)");

                var finalMessage = messageParts.Any() ? string.Join("، و", messageParts) + " بنجاح." : "لم يتم إجراء أي تغييرات.";

                return Json(new
                {
                    success = true,
                    updatedCount = updatedCount,
                    createdCount = createdCount,
                    skippedCount = skippedCount,
                    errors = errorLines,
                    message = finalMessage
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملف الإكسيل: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Branches()
        {
            var branches = await _examService.GetAllBranchesAsync();
            return View(branches);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddBranch(string name, string code, string? city = null)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "create"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, message = "Branch name is required." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                // Check if branch name already exists
                var exists = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Branches WHERE BranchName = @Name", new { Name = name.Trim() });
                if (exists > 0)
                    return Json(new { success = false, message = "Branch with this name already exists." });

                await conn.ExecuteAsync("INSERT INTO Branches (BranchName, BranchCode, City, IsActive) VALUES (@Name, @Code, @City, 1)", 
                    new { Name = name.Trim(), Code = code?.Trim(), City = city?.Trim() });
                return Json(new { success = true, message = "Branch created successfully." });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error adding branch: {ex.Message}");
                return Json(new { success = false, message = "An error occurred while adding the branch." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditBranch(int id, string name, string code, string? city = null)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, message = "Branch name is required." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var exists = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Branches WHERE BranchName = @Name AND Id != @Id", new { Name = name.Trim(), Id = id });
                if (exists > 0)
                    return Json(new { success = false, message = "Another branch with this name already exists." });

                await conn.ExecuteAsync("UPDATE Branches SET BranchName = @Name, BranchCode = @Code, City = @City WHERE Id = @Id", 
                    new { Id = id, Name = name.Trim(), Code = code?.Trim(), City = city?.Trim() });
                return Json(new { success = true, message = "Branch updated successfully." });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error editing branch: {ex.Message}");
                return Json(new { success = false, message = "An error occurred while updating the branch." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteBranch(int id)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "delete"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                
                // Check if users exist in this branch
                var usersCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM AspNetUsers WHERE BranchId = @Id", new { Id = id });
                if (usersCount > 0)
                    return Json(new { success = false, message = $"Cannot delete: {usersCount} users are assigned to this branch." });

                // Delete branch
                await conn.ExecuteAsync("DELETE FROM Branches WHERE Id = @Id", new { Id = id });
                return Json(new { success = true, message = "Branch deleted successfully." });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error deleting branch: {ex.Message}");
                return Json(new { success = false, message = "An error occurred while deleting the branch." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MergeBranch(int sourceId, int targetId)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Branches", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (sourceId == targetId)
                return Json(new { success = false, message = "Cannot merge a branch into itself." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                
                // Move users
                await conn.ExecuteAsync("UPDATE AspNetUsers SET BranchId = @TargetId WHERE BranchId = @SourceId", new { TargetId = targetId, SourceId = sourceId });
                await conn.ExecuteAsync("UPDATE CompanyTrainees SET BranchName = (SELECT BranchName FROM Branches WHERE Id = @TargetId) WHERE BranchName = (SELECT BranchName FROM Branches WHERE Id = @SourceId)", new { TargetId = targetId, SourceId = sourceId });
                
                // Delete source branch
                await conn.ExecuteAsync("DELETE FROM Branches WHERE Id = @SourceId", new { SourceId = sourceId });
                
                return Json(new { success = true, message = "Branch merged successfully." });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error merging branch: {ex.Message}");
                return Json(new { success = false, message = "An error occurred while merging." });
            }
        }

        [HttpGet]
        public async Task<IActionResult> Shifts()
        {
            using var conn = new SqlConnection(_connectionString);
            var sql = @"
                SELECT 
                    s.Id, 
                    s.ShiftName, 
                    s.StartTime, 
                    s.EndTime,
                    (SELECT COUNT(1) FROM AspNetUsers u WHERE u.ShiftId = s.Id) AS AssignedUsersCount,
                    sg.Id AS GroupId,
                    sg.GroupName,
                    sg.ColorCode AS GroupColor
                FROM Shifts s
                LEFT JOIN ShiftGroupItems sgi ON s.Id = sgi.ShiftId
                LEFT JOIN ShiftGroups sg ON sgi.GroupId = sg.Id
                ORDER BY s.StartTime ASC";

            var shifts = (await conn.QueryAsync<ShiftDto>(sql)).ToList();

            var groupsSql = @"
                SELECT sg.Id, sg.GroupName, sg.Description, sg.ColorCode,
                       COUNT(sgi.ShiftId) AS ShiftsCount
                FROM ShiftGroups sg
                LEFT JOIN ShiftGroupItems sgi ON sg.Id = sgi.GroupId
                GROUP BY sg.Id, sg.GroupName, sg.Description, sg.ColorCode
                ORDER BY sg.Id";

            var groups = (await conn.QueryAsync<ShiftGroupDto>(groupsSql)).ToList();
            ViewBag.ShiftGroups = groups;

            return View(shifts);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddShift(string name, string startTime, string endTime, int? groupId = null)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "create"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, message = "Shift name is required." });

            if (!TimeSpan.TryParse(startTime, out var parsedStart))
                return Json(new { success = false, message = "Invalid start time format (HH:mm expected)." });

            if (!TimeSpan.TryParse(endTime, out var parsedEnd))
                return Json(new { success = false, message = "Invalid end time format (HH:mm expected)." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var exists = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM Shifts WHERE ShiftName = @Name", 
                    new { Name = name.Trim() });

                if (exists > 0)
                    return Json(new { success = false, message = "A shift with this name already exists." });

                var existingByTime = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT TOP 1 Id, ShiftName, StartTime, EndTime
                    FROM Shifts
                    WHERE DATEPART(HOUR, StartTime) = @StartHour AND DATEPART(MINUTE, StartTime) = @StartMin
                      AND DATEPART(HOUR, EndTime) = @EndHour AND DATEPART(MINUTE, EndTime) = @EndMin",
                    new { StartHour = parsedStart.Hours, StartMin = parsedStart.Minutes, EndHour = parsedEnd.Hours, EndMin = parsedEnd.Minutes });

                if (existingByTime != null)
                {
                    return Json(new
                    {
                        success = false,
                        duplicateTime = true,
                        existingShiftId = (int)existingByTime.Id,
                        message = $"يوجد شيفت مسجل بالفعل بنفس توقيت البداية والنهاية وساعات العمل: '{existingByTime.ShiftName}' ({((TimeSpan)existingByTime.StartTime):hh\\:mm} - {((TimeSpan)existingByTime.EndTime):hh\\:mm})."
                    });
                }

                var newShiftId = await conn.ExecuteScalarAsync<int>(
                    "INSERT INTO Shifts (ShiftName, StartTime, EndTime) VALUES (@Name, @Start, @End); SELECT SCOPE_IDENTITY();",
                    new { Name = name.Trim(), Start = parsedStart, End = parsedEnd });

                if (groupId.HasValue && groupId.Value > 0)
                {
                    await conn.ExecuteAsync("INSERT INTO ShiftGroupItems (GroupId, ShiftId) VALUES (@GroupId, @ShiftId)", new { GroupId = groupId.Value, ShiftId = newShiftId });
                }

                return Json(new { success = true, message = "Shift created successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An error occurred: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EditShift(int id, string name, string startTime, string endTime, int? groupId = null)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (string.IsNullOrWhiteSpace(name))
                return Json(new { success = false, message = "Shift name is required." });

            if (!TimeSpan.TryParse(startTime, out var parsedStart))
                return Json(new { success = false, message = "Invalid start time format (HH:mm expected)." });

            if (!TimeSpan.TryParse(endTime, out var parsedEnd))
                return Json(new { success = false, message = "Invalid end time format (HH:mm expected)." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var exists = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM Shifts WHERE ShiftName = @Name AND Id != @Id", 
                    new { Name = name.Trim(), Id = id });

                if (exists > 0)
                    return Json(new { success = false, message = "Another shift with this name already exists." });

                var existingByTime = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT TOP 1 Id, ShiftName, StartTime, EndTime
                    FROM Shifts
                    WHERE DATEPART(HOUR, StartTime) = @StartHour AND DATEPART(MINUTE, StartTime) = @StartMin
                      AND DATEPART(HOUR, EndTime) = @EndHour AND DATEPART(MINUTE, EndTime) = @EndMin
                      AND Id != @Id",
                    new { Id = id, StartHour = parsedStart.Hours, StartMin = parsedStart.Minutes, EndHour = parsedEnd.Hours, EndMin = parsedEnd.Minutes });

                if (existingByTime != null)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"يوجد شيفت آخر مسجل بالفعل بنفس توقيت البداية والنهاية وساعات العمل: '{existingByTime.ShiftName}' ({((TimeSpan)existingByTime.StartTime):hh\\:mm} - {((TimeSpan)existingByTime.EndTime):hh\\:mm})."
                    });
                }

                await conn.ExecuteAsync(
                    "UPDATE Shifts SET ShiftName = @Name, StartTime = @Start, EndTime = @End WHERE Id = @Id",
                    new { Id = id, Name = name.Trim(), Start = parsedStart, End = parsedEnd });

                await conn.ExecuteAsync("DELETE FROM ShiftGroupItems WHERE ShiftId = @ShiftId", new { ShiftId = id });
                if (groupId.HasValue && groupId.Value > 0)
                {
                    await conn.ExecuteAsync("INSERT INTO ShiftGroupItems (GroupId, ShiftId) VALUES (@GroupId, @ShiftId)", new { GroupId = groupId.Value, ShiftId = id });
                }

                return Json(new { success = true, message = "Shift updated successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An error occurred: " + ex.Message });
            }
        }

        public class MergeShiftsRequest
        {
            public int TargetShiftId { get; set; }
            public List<int> SourceShiftIds { get; set; } = new();
        }

        [HttpGet]
        public async Task<IActionResult> GetDuplicateTimeShifts()
        {
            using var conn = new SqlConnection(_connectionString);
            var all = (await conn.QueryAsync<ShiftDto>(@"
                SELECT s.Id, s.ShiftName, s.StartTime, s.EndTime,
                       (SELECT COUNT(1) FROM AspNetUsers u WHERE u.ShiftId = s.Id) AS AssignedUsersCount
                FROM Shifts s
                ORDER BY s.StartTime, s.EndTime, AssignedUsersCount DESC, s.Id ASC")).ToList();

            var groups = all
                .GroupBy(s => $"{s.StartTime.Hours:D2}:{s.StartTime.Minutes:D2}-{s.EndTime.Hours:D2}:{s.EndTime.Minutes:D2}")
                .Where(g => g.Count() > 1)
                .Select(g => new
                {
                    timeKey = g.Key,
                    startTime = g.First().StartTime.ToString(@"hh\:mm"),
                    endTime = g.First().EndTime.ToString(@"hh\:mm"),
                    durationHours = Math.Round((g.First().EndTime >= g.First().StartTime
                        ? (g.First().EndTime - g.First().StartTime)
                        : (TimeSpan.FromHours(24) - g.First().StartTime + g.First().EndTime)).TotalHours, 1),
                    shifts = g.Select(x => new
                    {
                        id = x.Id,
                        shiftName = x.ShiftName,
                        assignedUsersCount = x.AssignedUsersCount
                    }).ToList()
                })
                .ToList();

            return Json(new { success = true, groups });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MergeShifts([FromBody] MergeShiftsRequest req)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (req == null || req.TargetShiftId <= 0 || req.SourceShiftIds == null || !req.SourceShiftIds.Any())
            {
                return Json(new { success = false, message = "يرجى اختيار الشيفت الأساسي والشيفتات المراد دمجها." });
            }

            var sourceIds = req.SourceShiftIds.Where(id => id > 0 && id != req.TargetShiftId).Distinct().ToList();
            if (!sourceIds.Any())
            {
                return Json(new { success = false, message = "لا توجد شيفتات مكررة مختلفة لدمجها." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            using var tx = conn.BeginTransaction();
            try
            {
                var targetShift = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT Id, ShiftName FROM Shifts WHERE Id = @Id",
                    new { Id = req.TargetShiftId }, transaction: tx);
                if (targetShift == null)
                {
                    tx.Rollback();
                    return Json(new { success = false, message = "الشيفت المختار غير موجود." });
                }

                int movedUsers = await conn.ExecuteAsync(
                    "UPDATE AspNetUsers SET ShiftId = @TargetId WHERE ShiftId IN @SourceIds",
                    new { TargetId = req.TargetShiftId, SourceIds = sourceIds }, transaction: tx);

                await conn.ExecuteAsync(@"
                    DELETE FROM ShiftGroupItems
                    WHERE ShiftId IN @SourceIds
                      AND GroupId IN (SELECT GroupId FROM ShiftGroupItems WHERE ShiftId = @TargetId)",
                    new { TargetId = req.TargetShiftId, SourceIds = sourceIds }, transaction: tx);

                await conn.ExecuteAsync(
                    "UPDATE ShiftGroupItems SET ShiftId = @TargetId WHERE ShiftId IN @SourceIds",
                    new { TargetId = req.TargetShiftId, SourceIds = sourceIds }, transaction: tx);

                int deletedShifts = await conn.ExecuteAsync(
                    "DELETE FROM Shifts WHERE Id IN @SourceIds",
                    new { SourceIds = sourceIds }, transaction: tx);

                tx.Commit();
                return Json(new
                {
                    success = true,
                    movedUsers,
                    deletedShifts,
                    message = $"تم الدمج بنجاح في '{targetShift.ShiftName}': تم نقل {movedUsers} موظف وحذف {deletedShifts} شيفت مكرر."
                });
            }
            catch (Exception ex)
            {
                tx.Rollback();
                return Json(new { success = false, message = "حدث خطأ أثناء الدمج: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetShiftGroups()
        {
            using var conn = new SqlConnection(_connectionString);
            var groups = (await conn.QueryAsync<ShiftGroupDto>(@"
                SELECT sg.Id, sg.GroupName, sg.Description, sg.ColorCode,
                       COUNT(sgi.ShiftId) AS ShiftsCount
                FROM ShiftGroups sg
                LEFT JOIN ShiftGroupItems sgi ON sg.Id = sgi.GroupId
                GROUP BY sg.Id, sg.GroupName, sg.Description, sg.ColorCode
                ORDER BY sg.Id")).ToList();

            var mappings = (await conn.QueryAsync<(int GroupId, int ShiftId)>("SELECT GroupId, ShiftId FROM ShiftGroupItems")).ToList();
            foreach (var g in groups)
            {
                g.ShiftIds = mappings.Where(m => m.GroupId == g.Id).Select(m => m.ShiftId).ToList();
            }

            return Json(new { success = true, groups });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveShiftGroup([FromBody] SaveShiftGroupRequest req)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.GroupName))
            {
                return Json(new { success = false, message = "اسم مجموعة الشيفتات مطلوب." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                int groupId;
                if (req.Id.HasValue && req.Id.Value > 0)
                {
                    groupId = req.Id.Value;
                    await conn.ExecuteAsync(@"
                        UPDATE ShiftGroups 
                        SET GroupName = @GroupName, Description = @Description, ColorCode = @ColorCode
                        WHERE Id = @Id",
                        new { Id = groupId, GroupName = req.GroupName.Trim(), Description = req.Description, ColorCode = req.ColorCode ?? "#7C3AED" });

                    await conn.ExecuteAsync("DELETE FROM ShiftGroupItems WHERE GroupId = @GroupId", new { GroupId = groupId });
                }
                else
                {
                    groupId = await conn.ExecuteScalarAsync<int>(@"
                        INSERT INTO ShiftGroups (GroupName, Description, ColorCode)
                        VALUES (@GroupName, @Description, @ColorCode);
                        SELECT SCOPE_IDENTITY();",
                        new { GroupName = req.GroupName.Trim(), Description = req.Description, ColorCode = req.ColorCode ?? "#7C3AED" });
                }

                if (req.ShiftIds != null && req.ShiftIds.Any())
                {
                    foreach (var sId in req.ShiftIds.Distinct())
                    {
                        await conn.ExecuteAsync("INSERT INTO ShiftGroupItems (GroupId, ShiftId) VALUES (@GroupId, @ShiftId)", new { GroupId = groupId, ShiftId = sId });
                    }
                }

                return Json(new { success = true, message = "تم حفظ مجموعة الشيفتات وتعيين الشيفتات بنجاح.", groupId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "خطأ أثناء حفظ المجموعة: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteShiftGroup(int id)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "delete"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("DELETE FROM ShiftGroups WHERE Id = @Id", new { Id = id });
                return Json(new { success = true, message = "تم حذف مجموعة الشيفتات بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "خطأ أثناء حذف المجموعة: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteShift(int id)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "delete"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                var assignedCount = await conn.ExecuteScalarAsync<int>(
                    "SELECT COUNT(1) FROM AspNetUsers WHERE ShiftId = @Id", 
                    new { Id = id });

                if (assignedCount > 0)
                    return Json(new { success = false, message = $"Cannot delete this shift: {assignedCount} user(s) are currently assigned to it. Please reassign them first." });

                await conn.ExecuteAsync("DELETE FROM Shifts WHERE Id = @Id", new { Id = id });
                return Json(new { success = true, message = "Shift deleted successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "An error occurred: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetShiftDetails(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            var shift = await conn.QueryFirstOrDefaultAsync<ShiftDto>(
                "SELECT Id, ShiftName, StartTime, EndTime FROM Shifts WHERE Id = @Id",
                new { Id = id });

            if (shift == null) return NotFound();

            return Json(new
            {
                id = shift.Id,
                name = shift.ShiftName,
                startTime = shift.StartTime.ToString(@"hh\:mm"),
                endTime = shift.EndTime.ToString(@"hh\:mm"),
                durationHours = shift.DurationHours,
                isOvernight = shift.IsOvernight
            });
        }

        [HttpGet]
        public async Task<IActionResult> DownloadShiftsTemplate()
        {
            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Shifts Definition");

                worksheet.Cell(1, 1).Value = "اسم الشيفت (Shift Name)";
                worksheet.Cell(1, 2).Value = "وقت البداية (Start Time - e.g. 08:00 AM)";
                worksheet.Cell(1, 3).Value = "وقت النهاية (End Time - e.g. 04:00 PM)";

                var headerRange = worksheet.Range("A1:C1");
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#4f46e5"); // Indigo 600
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                // Sample rows with standard 12-hour AM/PM format
                worksheet.Cell(2, 1).Value = "Morning Shift A";
                worksheet.Cell(2, 2).Value = "08:00 AM";
                worksheet.Cell(2, 3).Value = "04:00 PM";

                worksheet.Cell(3, 1).Value = "Evening Shift B";
                worksheet.Cell(3, 2).Value = "04:00 PM";
                worksheet.Cell(3, 3).Value = "12:00 AM";

                worksheet.Cell(4, 1).Value = "Night Shift C";
                worksheet.Cell(4, 2).Value = "10:00 PM";
                worksheet.Cell(4, 3).Value = "06:00 AM";

                for (int row = 2; row <= 15; row++)
                {
                    for (int col = 1; col <= 3; col++)
                    {
                        worksheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        worksheet.Cell(row, col).Style.Border.OutsideBorderColor = XLColor.FromHtml("#cbd5e1");
                    }
                }

                worksheet.Column(1).Width = 32;
                worksheet.Column(2).Width = 35;
                worksheet.Column(3).Width = 35;

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    var content = stream.ToArray();
                    return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Shifts_Definition_Template.xlsx");
                }
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ImportShiftsFromExcel(IFormFile shiftsExcelFile)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "Shifts", "create"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (shiftsExcelFile == null || shiftsExcelFile.Length == 0)
            {
                return Json(new { success = false, message = "يرجى اختيار ملف إكسيل (.xlsx أو .xls)." });
            }

            var ext = Path.GetExtension(shiftsExcelFile.FileName);
            if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { success = false, message = "صيغة الملف غير مدعومة. يرجى رفع ملف إكسيل بصيغة .xlsx." });
            }

            int insertedCount = 0;
            int updatedCount = 0;
            int reusedCount = 0;
            var errorLines = new List<string>();

            try
            {
                using var memoryStream = new MemoryStream();
                await shiftsExcelFile.CopyToAsync(memoryStream);
                memoryStream.Position = 0;

                using var workbook = new XLWorkbook(memoryStream);
                var worksheet = workbook.Worksheets.FirstOrDefault();
                if (worksheet == null)
                {
                    return Json(new { success = false, message = "ملف الإكسيل لا يحتوي على أي صفحات عمل." });
                }

                var headers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var headerRow = 1;

                for (int r = 1; r <= 5; r++)
                {
                    headers.Clear();
                    for (int col = 1; col <= 20; col++)
                    {
                        var val = worksheet.Cell(r, col).Value.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val) && !headers.ContainsKey(val))
                        {
                            headers[val] = col;
                        }
                    }

                    if (headers.ContainsKey("ShiftName") || headers.ContainsKey("اسم الشيفت") || 
                        headers.ContainsKey("Shift") || headers.ContainsKey("الشيفت") || 
                        headers.ContainsKey("StartTime") || headers.ContainsKey("وقت البداية") || 
                        headers.ContainsKey("من") || headers.ContainsKey("From"))
                    {
                        headerRow = r;
                        break;
                    }
                }

                var usedCols = new HashSet<int>();

                int? GetCol(params string[] possibleNames)
                {
                    foreach (var name in possibleNames)
                    {
                        var clean = name.Trim();
                        if (headers.TryGetValue(clean, out var colIndex) && !usedCols.Contains(colIndex))
                        {
                            usedCols.Add(colIndex);
                            return colIndex;
                        }
                    }

                    foreach (var name in possibleNames)
                    {
                        var normTarget = name.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                        foreach (var kvp in headers)
                        {
                            if (usedCols.Contains(kvp.Value)) continue;
                            var normHeader = kvp.Key.Replace(" ", "").Replace("_", "").Replace("-", "").Trim();
                            if (string.Equals(normTarget, normHeader, StringComparison.OrdinalIgnoreCase))
                            {
                                usedCols.Add(kvp.Value);
                                return kvp.Value;
                            }
                        }
                    }

                    return null;
                }

                int? colName = GetCol("اسم الشيفت (Shift Name)", "ShiftName", "Shift Name", "اسم الشيفت", "Shift", "الشيفت", "الوردية", "اسم الوردية");
                int? colStart = GetCol("وقت البداية (Start Time - HH:mm)", "StartTime", "Start Time", "وقت البداية", "من", "From", "Start", "البداية");
                int? colEnd = GetCol("وقت النهاية (End Time - HH:mm)", "EndTime", "End Time", "وقت النهاية", "إلى", "الى", "To", "End", "النهاية");

                if (colName == null || colStart == null || colEnd == null)
                {
                    return Json(new
                    {
                        success = false,
                        message = "الأعمدة المطلوبة في ملف الإكسيل غير مكتملة.<br/>الأعمدة المطلوبة:<br/>1. <b>اسم الشيفت</b> (ShiftName)<br/>2. <b>وقت البداية</b> (StartTime)<br/>3. <b>وقت النهاية</b> (EndTime)"
                    });
                }

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var cellName = worksheet.Cell(row, colName.Value);
                    string rawName = cellName.Value.ToString()?.Trim();

                    var cellStart = worksheet.Cell(row, colStart.Value);
                    var cellEnd = worksheet.Cell(row, colEnd.Value);

                    if (string.IsNullOrWhiteSpace(rawName) && cellStart.IsEmpty() && cellEnd.IsEmpty())
                    {
                        continue; // Empty row
                    }

                    if (string.IsNullOrWhiteSpace(rawName))
                    {
                        errorLines.Add($"السطر {row}: اسم الشيفت فارغ.");
                        continue;
                    }

                    if (!TryParseExcelTime(cellStart, out var parsedStart))
                    {
                        errorLines.Add($"السطر {row}: وقت بداية غير صالح للشيفت '{rawName}'. (الصيغة المتوقعة مثل 08:00 AM أو 04:00 PM).");
                        continue;
                    }

                    if (!TryParseExcelTime(cellEnd, out var parsedEnd))
                    {
                        errorLines.Add($"السطر {row}: وقت نهاية غير صالح للشيفت '{rawName}'. (الصيغة المتوقعة مثل 04:00 PM أو 12:00 AM).");
                        continue;
                    }

                    // Validate if a shift with the exact same StartTime & EndTime (and duration) already exists
                    var existingByTime = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT TOP 1 Id, ShiftName
                        FROM Shifts
                        WHERE DATEPART(HOUR, StartTime) = @StartHour AND DATEPART(MINUTE, StartTime) = @StartMin
                          AND DATEPART(HOUR, EndTime) = @EndHour AND DATEPART(MINUTE, EndTime) = @EndMin",
                        new { StartHour = parsedStart.Hours, StartMin = parsedStart.Minutes, EndHour = parsedEnd.Hours, EndMin = parsedEnd.Minutes });

                    if (existingByTime != null)
                    {
                        // Reuse existing shift with identical timing instead of creating a duplicate
                        reusedCount++;
                        continue;
                    }

                    // Check if shift already exists by name
                    var existingByName = await conn.QueryFirstOrDefaultAsync<dynamic>(
                        "SELECT Id, ShiftName FROM Shifts WHERE LOWER(LTRIM(RTRIM(ShiftName))) = LOWER(@Name)",
                        new { Name = rawName.Trim() });

                    if (existingByName != null)
                    {
                        int shiftId = (int)existingByName.Id;
                        await conn.ExecuteAsync(
                            "UPDATE Shifts SET StartTime = @Start, EndTime = @End WHERE Id = @Id",
                            new { Id = shiftId, Start = parsedStart, End = parsedEnd });
                        updatedCount++;
                    }
                    else
                    {
                        await conn.ExecuteAsync(
                            "INSERT INTO Shifts (ShiftName, StartTime, EndTime) VALUES (@Name, @Start, @End)",
                            new { Name = rawName.Trim(), Start = parsedStart, End = parsedEnd });
                        insertedCount++;
                    }
                }

                var msg = $"تم حفظ الشيفتات بنجاح. (إضافة {insertedCount} شيفت جديد، ربط/مطابقة {reusedCount} شيفت موجود بنفس التوقيت، وتحديث {updatedCount} شيفت)";

                return Json(new
                {
                    success = true,
                    insertedCount = insertedCount,
                    updatedCount = updatedCount,
                    reusedCount = reusedCount,
                    errors = errorLines,
                    message = msg
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملف الإكسيل: " + ex.Message });
            }
        }

        private static bool TryParseExcelTime(IXLCell cell, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            if (cell == null || cell.IsEmpty()) return false;

            try
            {
                if (cell.DataType == XLDataType.DateTime)
                {
                    time = cell.GetDateTime().TimeOfDay;
                    return true;
                }

                if (cell.DataType == XLDataType.TimeSpan)
                {
                    time = cell.GetTimeSpan();
                    return true;
                }

                if (cell.DataType == XLDataType.Number)
                {
                    double val = cell.GetDouble();
                    if (val >= 0 && val < 1)
                    {
                        time = TimeSpan.FromDays(val);
                        return true;
                    }
                }

                string str = cell.Value.ToString()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(str)) return false;

                // Normalize Arabic AM/PM indicators to standard English AM/PM
                string normalized = str
                    .Replace("مساءً", "PM")
                    .Replace("صباحاً", "AM")
                    .Replace("مساء", "PM")
                    .Replace("صباح", "AM")
                    .Replace("م", "PM")
                    .Replace("ص", "AM")
                    .Trim();

                if (TimeSpan.TryParse(normalized, out time)) return true;

                if (DateTime.TryParse(normalized, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.NoCurrentDateDefault, out var dtInv))
                {
                    time = dtInv.TimeOfDay;
                    return true;
                }

                if (DateTime.TryParse(normalized, out var dt))
                {
                    time = dt.TimeOfDay;
                    return true;
                }

                // Try specific 12-hour and 24-hour patterns
                string[] formats = new[]
                {
                    "hh:mm tt", "h:mm tt", "hh:mmtt", "h:mmtt", "h tt", "hh tt",
                    "HH:mm", "H:mm", "hh:mm:ss tt", "HH:mm:ss"
                };

                if (DateTime.TryParseExact(normalized, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.NoCurrentDateDefault, out var dtExact))
                {
                    time = dtExact.TimeOfDay;
                    return true;
                }
            }
            catch
            {
                // Fallback to false
            }

            return false;
        }

        private static bool TryParseShiftTimeText(string raw, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string normalized = raw
                .Replace("مساءً", "PM")
                .Replace("صباحاً", "AM")
                .Replace("مساء", "PM")
                .Replace("صباح", "AM")
                .Replace("م", "PM")
                .Replace("ص", "AM")
                .Trim();

            if (DateTime.TryParse(normalized, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.NoCurrentDateDefault, out var dt))
            {
                time = dt.TimeOfDay;
                return true;
            }
            if (TimeSpan.TryParse(normalized, out var ts))
            {
                time = ts;
                return true;
            }
            return false;
        }

        private static bool TryParseShiftTimeRange(string? raw, out TimeSpan startTime, out TimeSpan endTime)
        {
            startTime = TimeSpan.Zero;
            endTime = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            var cleaned = raw.Trim();
            foreach (var sep in new[] { " - ", "-", " to ", " TO ", " إلى ", " الى ", "->", "|" })
            {
                var parts = cleaned.Split(new[] { sep }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2
                    && TryParseShiftTimeText(parts[0], out var s)
                    && TryParseShiftTimeText(parts[1], out var e))
                {
                    startTime = s;
                    endTime = e;
                    return true;
                }
            }
            return false;
        }

        private static async Task<(int? ShiftId, bool CreatedNew)> ResolveOrCreateShiftByWindowAsync(
            SqlConnection conn,
            List<ShiftDto> allShifts,
            string? rawShiftVal,
            TimeSpan? explicitStart,
            TimeSpan? explicitEnd,
            bool autoCreateIfMissing)
        {
            if (!string.IsNullOrWhiteSpace(rawShiftVal))
            {
                var byNameOrId = ShiftNameResolver.ResolveShiftId(rawShiftVal, allShifts);
                if (byNameOrId.HasValue)
                    return (byNameOrId.Value, false);
            }

            TimeSpan? st = explicitStart;
            TimeSpan? en = explicitEnd;
            if ((!st.HasValue || !en.HasValue) && TryParseShiftTimeRange(rawShiftVal, out var parsedS, out var parsedE))
            {
                st = parsedS;
                en = parsedE;
            }

            if (!st.HasValue || !en.HasValue)
                return (null, false);

            var existingByTime = allShifts.FirstOrDefault(s =>
                s.StartTime.Hours == st.Value.Hours && s.StartTime.Minutes == st.Value.Minutes &&
                s.EndTime.Hours == en.Value.Hours && s.EndTime.Minutes == en.Value.Minutes);

            if (existingByTime != null)
                return (existingByTime.Id, false);

            if (!autoCreateIfMissing)
                return (null, false);

            string newName = (!string.IsNullOrWhiteSpace(rawShiftVal) && !TryParseShiftTimeRange(rawShiftVal, out _, out _))
                ? rawShiftVal.Trim()
                : $"SH-{st.Value:hhmm}-{en.Value:hhmm}";

            if (allShifts.Any(s => string.Equals(s.ShiftName?.Trim(), newName, StringComparison.OrdinalIgnoreCase)))
            {
                newName = $"{newName} ({st.Value:hh\\:mm}-{en.Value:hh\\:mm})";
            }

            int newId = await conn.ExecuteScalarAsync<int>(
                "INSERT INTO Shifts (ShiftName, StartTime, EndTime) VALUES (@Name, @Start, @End); SELECT CAST(SCOPE_IDENTITY() AS INT);",
                new { Name = newName, Start = st.Value, End = en.Value });

            allShifts.Add(new ShiftDto
            {
                Id = newId,
                ShiftName = newName,
                StartTime = st.Value,
                EndTime = en.Value
            });

            return (newId, true);
        }

        private static bool _assignmentFeedbackColumnsEnsured = false;
        private async Task EnsureAssignmentFeedbackColumnsAsync(SqlConnection conn)
        {
            if (_assignmentFeedbackColumnsEnsured) return;
            try
            {
                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerComment')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerComment NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerCommentUpdatedAt')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerCommentUpdatedAt DATETIME NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerCommentBy')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerCommentBy NVARCHAR(256) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserExamAttempts') AND name = 'TrainerComment')
                        ALTER TABLE dbo.UserExamAttempts ADD TrainerComment NVARCHAR(MAX) NULL;
                ");
                _assignmentFeedbackColumnsEnsured = true;
            }
            catch { }
        }

        [HttpGet("Admin/Assignments")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> Assignments()
        {
            ViewBag.Title = "Wave Assignments";
            using var conn = new SqlConnection(_connectionString);
            var waves = await conn.QueryAsync<dynamic>("SELECT Id, WaveName FROM dbo.TrainingWaves WITH (NOLOCK) ORDER BY Id DESC");
            ViewBag.Waves = waves;
            return View();
        }

        [HttpGet("Admin/GetAssignmentAttempts/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> GetAssignmentAttempts(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await EnsureAssignmentFeedbackColumnsAsync(conn);

                var assignment = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT WaveId, ISNULL(PharmacistMaxScore, 0) AS PharmacistMaxScore, ISNULL(AssistantMaxScore, 0) AS AssistantMaxScore FROM dbo.Assignments WITH (NOLOCK) WHERE Id = @AssignmentId",
                    new { AssignmentId = id });
                if (assignment == null) return NotFound(new { message = "Assignment not found." });

                try
                {
                    var expiredAttemptIds = (await conn.QueryAsync<int>(@"
                        SELECT TOP 25 sa.Id
                        FROM dbo.StudentAssignmentAttempts sa WITH (NOLOCK)
                        INNER JOIN dbo.Assignments a WITH (NOLOCK) ON sa.AssignmentId = a.Id
                        WHERE sa.AssignmentId = @AssignmentId AND sa.Status = 'InProgress' AND a.ScheduledEndTime < GETDATE()",
                        new { AssignmentId = id }, commandTimeout: 10)).ToList();
                    foreach (var expId in expiredAttemptIds)
                    {
                        try
                        {
                            await conn.ExecuteAsync("dbo.sp_GradeAssignmentAttempt", new { AttemptId = expId }, commandType: CommandType.StoredProcedure, commandTimeout: 10);
                        }
                        catch { }
                    }
                }
                catch { }

                int waveId = Convert.ToInt32(assignment.WaveId);
                decimal pharmMax = Convert.ToDecimal(assignment.PharmacistMaxScore);
                decimal assistMax = Convert.ToDecimal(assignment.AssistantMaxScore);

                var attempts = await conn.QueryAsync<dynamic>(@"
                    WITH LatestAttempts AS (
                        SELECT Id AS AttemptId, Score, Status, StartTime, EndTime, UserId, AssignmentId,
                               TrainerComment, TrainerCommentUpdatedAt, TrainerCommentBy,
                               ROW_NUMBER() OVER (PARTITION BY UserId, AssignmentId ORDER BY CASE WHEN Status = 'Completed' THEN 1 WHEN Status = 'InProgress' THEN 2 ELSE 3 END, Id DESC) AS rn
                        FROM dbo.StudentAssignmentAttempts WITH (NOLOCK)
                        WHERE AssignmentId = @AssignmentId
                    )
                    SELECT att.AttemptId, att.Score, 
                           COALESCE(att.Status, 'Not Started') AS Status, 
                           att.StartTime, att.EndTime, 
                           att.TrainerComment, att.TrainerCommentUpdatedAt, att.TrainerCommentBy,
                           u.FullName, u.Email, u.UserName, u.UserCode,
                           r.Name AS RoleName,
                           b.BranchName
                    FROM (
                        SELECT DISTINCT UserId
                        FROM dbo.UserWaves WITH (NOLOCK)
                        WHERE WaveId = @WaveId
                          AND ISNULL(IsDeactivated, 0) = 0
                          AND ISNULL(IsActive, 1) = 1
                          AND ISNULL(ApprovalStatus, 'Approved') = 'Approved'
                    ) uw
                    INNER JOIN dbo.AspNetUsers u WITH (NOLOCK) ON uw.UserId = u.Id
                    LEFT JOIN dbo.Branches b WITH (NOLOCK) ON b.Id = u.BranchId
                    LEFT JOIN dbo.AspNetUserRoles ur WITH (NOLOCK) ON u.Id = ur.UserId
                    LEFT JOIN dbo.AspNetRoles r WITH (NOLOCK) ON ur.RoleId = r.Id
                    LEFT JOIN LatestAttempts att ON att.UserId = u.Id AND att.rn = 1
                    WHERE (
                        att.AttemptId IS NOT NULL
                        OR (@PharmMax > 0 AND @AssistMax > 0)
                        OR (@PharmMax > 0 AND (LOWER(ISNULL(r.Name, '')) LIKE '%pharmacist%' OR ISNULL(r.Name, '') LIKE N'%صيدل%' OR LOWER(ISNULL(r.Name, '')) LIKE '%doctor%'))
                        OR (@AssistMax > 0 AND (LOWER(ISNULL(r.Name, '')) LIKE '%assistant%' OR ISNULL(r.Name, '') LIKE N'%مساعد%'))
                    )
                    ORDER BY CASE WHEN att.Status = 'Completed' THEN 1 WHEN att.Status = 'InProgress' THEN 2 ELSE 3 END, u.FullName",
                    new { AssignmentId = id, WaveId = waveId, PharmMax = pharmMax, AssistMax = assistMax }, commandTimeout: 30);

                var result = attempts.Select(x => new {
                    attemptId = x.AttemptId,
                    fullName = x.FullName,
                    email = x.Email,
                    userName = x.UserName,
                    roleName = x.RoleName,
                    userCode = x.UserCode,
                    score = x.Score,
                    status = x.Status,
                    trainerComment = (string)(x.TrainerComment ?? ""),
                    trainerCommentUpdatedAt = x.TrainerCommentUpdatedAt != null ? ((DateTime)x.TrainerCommentUpdatedAt).ToString("yyyy-MM-dd HH:mm") : null,
                    trainerCommentBy = (string)(x.TrainerCommentBy ?? ""),
                    startTime = x.StartTime != null ? ((DateTime)x.StartTime).ToString("yyyy-MM-dd HH:mm:ss") : null,
                    endTime = x.EndTime != null ? ((DateTime)x.EndTime).ToString("yyyy-MM-dd HH:mm:ss") : null
                });

                return Json(result);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { message = "حدث خطأ أثناء تحميل المحاولات: " + ex.Message });
            }
        }

        public class AdminSaveAssignmentFeedbackDto
        {
            public int AttemptId { get; set; }
            public string? Comment { get; set; }
        }

        [HttpPost("Admin/SaveAssignmentAttemptFeedback")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SaveAssignmentAttemptFeedback([FromBody] AdminSaveAssignmentFeedbackDto model)
        {
            if (model == null || model.AttemptId <= 0)
                return BadRequest(new { success = false, message = "بيانات غير صالحة." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await EnsureAssignmentFeedbackColumnsAsync(conn);

                var userName = User.Identity?.Name ?? User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? "Admin";

                int rows = await conn.ExecuteAsync(@"
                    UPDATE dbo.StudentAssignmentAttempts
                    SET TrainerComment = @Comment,
                        TrainerCommentUpdatedAt = GETDATE(),
                        TrainerCommentBy = @Trainer
                    WHERE Id = @AttemptId",
                    new { Comment = model.Comment?.Trim(), Trainer = userName, AttemptId = model.AttemptId });

                if (rows > 0)
                {
                    return Json(new { success = true, message = "تم حفظ ملاحظات وتوجيهات المدرب بنجاح." });
                }
                return Json(new { success = false, message = "لم يتم العثور على محاولة التكليف." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "خطأ: " + ex.Message });
            }
        }

        [HttpPost("Admin/DeleteAssignmentAttempt/{attemptId}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteAssignmentAttempt(int attemptId)
        {
            if (attemptId <= 0)
                return BadRequest(new { success = false, message = "معرف المحاولة غير صالح." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.ExecuteAsync("DELETE FROM dbo.StudentAssignmentAnswers WHERE AttemptId = @AttemptId", new { AttemptId = attemptId });
                int affected = await conn.ExecuteAsync("DELETE FROM dbo.StudentAssignmentAttempts WHERE Id = @AttemptId", new { AttemptId = attemptId });
                if (affected > 0)
                {
                    return Json(new { success = true, message = "تم حذف محاولة الطالب بنجاح." });
                }
                return Json(new { success = false, message = "لم يتم العثور على المحاولة أو تم حذفها بالفعل." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء حذف المحاولة: " + ex.Message });
            }
        }

        [HttpGet("Admin/ExportAssignmentAttemptsToExcel/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ExportAssignmentAttemptsToExcel(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await EnsureAssignmentFeedbackColumnsAsync(conn);
                
                var assignment = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    "SELECT Title, WaveId, ISNULL(PharmacistMaxScore, 0) AS PharmacistMaxScore, ISNULL(AssistantMaxScore, 0) AS AssistantMaxScore FROM dbo.Assignments WHERE Id = @Id",
                    new { Id = id });
                if (assignment == null) return NotFound();
                string assignmentTitle = assignment.Title ?? "Assignment";
                int waveId = (int)assignment.WaveId;
                decimal pharmMax = (decimal)assignment.PharmacistMaxScore;
                decimal assistMax = (decimal)assignment.AssistantMaxScore;

                var attempts = await conn.QueryAsync<dynamic>(@"
                    WITH LatestAttempts AS (
                        SELECT Id AS AttemptId, Score, Status, StartTime, EndTime, UserId, AssignmentId,
                               TrainerComment, TrainerCommentUpdatedAt, TrainerCommentBy,
                               ROW_NUMBER() OVER (PARTITION BY UserId, AssignmentId ORDER BY CASE WHEN Status = 'Completed' THEN 1 WHEN Status = 'InProgress' THEN 2 ELSE 3 END, Id DESC) AS rn
                        FROM dbo.StudentAssignmentAttempts
                        WHERE AssignmentId = @AssignmentId
                    )
                    SELECT att.AttemptId, att.Score, 
                           COALESCE(att.Status, 'Not Started') AS Status, 
                           att.StartTime, att.EndTime, 
                           att.TrainerComment, att.TrainerCommentUpdatedAt, att.TrainerCommentBy,
                           u.FullName, u.Email, u.UserName, u.UserCode,
                           r.Name AS RoleName,
                           b.BranchName
                    FROM (
                        SELECT DISTINCT UserId
                        FROM dbo.UserWaves
                        WHERE WaveId = @WaveId
                          AND ISNULL(IsDeactivated, 0) = 0
                          AND ISNULL(IsActive, 1) = 1
                          AND ISNULL(ApprovalStatus, 'Approved') = 'Approved'
                    ) uw
                    INNER JOIN dbo.AspNetUsers u ON uw.UserId = u.Id
                    LEFT JOIN dbo.Branches b ON b.Id = u.BranchId
                    LEFT JOIN dbo.AspNetUserRoles ur ON u.Id = ur.UserId
                    LEFT JOIN dbo.AspNetRoles r ON ur.RoleId = r.Id
                    LEFT JOIN LatestAttempts att ON att.UserId = u.Id AND att.rn = 1
                    WHERE (
                        att.AttemptId IS NOT NULL
                        OR (@PharmMax > 0 AND @AssistMax > 0)
                        OR (@PharmMax > 0 AND (LOWER(ISNULL(r.Name, '')) LIKE '%pharmacist%' OR ISNULL(r.Name, '') LIKE N'%صيدل%' OR LOWER(ISNULL(r.Name, '')) LIKE '%doctor%'))
                        OR (@AssistMax > 0 AND (LOWER(ISNULL(r.Name, '')) LIKE '%assistant%' OR ISNULL(r.Name, '') LIKE N'%مساعد%'))
                    )
                    ORDER BY CASE WHEN att.Status = 'Completed' THEN 1 WHEN att.Status = 'InProgress' THEN 2 ELSE 3 END, u.FullName",
                    new { AssignmentId = id, WaveId = waveId, PharmMax = pharmMax, AssistMax = assistMax });

                using (var workbook = new ClosedXML.Excel.XLWorkbook())
                {
                    var worksheet = workbook.Worksheets.Add("Assignment Attempts");
                    var currentRow = 1;

                    // Header Info
                    worksheet.Cell(currentRow, 1).Value = "Assignment:";
                    worksheet.Cell(currentRow, 2).Value = assignmentTitle;
                    currentRow++;
                    worksheet.Cell(currentRow, 1).Value = "Generated:";
                    worksheet.Cell(currentRow, 2).Value = DateTime.Now.ToString("g");
                    currentRow += 2;

                    string[] headers = { "Student Name", "Email", "User Code", "Role", "Status", "Start Time", "Submit Time", "Score", "Trainer Feedback & Focus Points" };
                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = worksheet.Cell(currentRow, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#4F46E5");
                        cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                    }

                    foreach (var att in attempts)
                    {
                        currentRow++;
                        worksheet.Cell(currentRow, 1).Value = (string)(att.FullName ?? att.UserName);
                        worksheet.Cell(currentRow, 2).Value = (string)att.Email;
                        worksheet.Cell(currentRow, 3).Value = (string)(att.UserCode ?? "");
                        worksheet.Cell(currentRow, 4).Value = (string)(att.RoleName ?? "Pharmacist");
                        worksheet.Cell(currentRow, 5).Value = (string)att.Status;
                        worksheet.Cell(currentRow, 6).Value = att.StartTime != null ? ((DateTime)att.StartTime).ToString("yyyy-MM-dd HH:mm:ss") : "";
                        worksheet.Cell(currentRow, 7).Value = att.EndTime != null ? ((DateTime)att.EndTime).ToString("yyyy-MM-dd HH:mm:ss") : "";
                        worksheet.Cell(currentRow, 8).Value = att.Status == "Completed" ? $"{att.Score} pts" : "--";
                        worksheet.Cell(currentRow, 9).Value = (string)(att.TrainerComment ?? "");
                    }

                    worksheet.Columns().AdjustToContents();

                    using (var stream = new System.IO.MemoryStream())
                    {
                        workbook.SaveAs(stream);
                        var content = stream.ToArray();
                        return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Assignment_Attempts_{id}.xlsx");
                    }
                }
            }
            catch (Exception ex)
            {
                return BadRequest("Error exporting to Excel: " + ex.Message);
            }
        }

        [HttpPost("Admin/GetAssignmentsPaged")]
        public async Task<IActionResult> GetAssignmentsPaged()
        {
            var draw = Request.Form["draw"].FirstOrDefault();
            var start = Request.Form["start"].FirstOrDefault();
            var length = Request.Form["length"].FirstOrDefault();
            var searchValue = Request.Form["search[value]"].FirstOrDefault();
            var waveIdStr = Request.Form["waveId"].FirstOrDefault();
            var roleFilter = (Request.Form["role"].FirstOrDefault() ?? "").Trim();
            var categoryFilter = (Request.Form["category"].FirstOrDefault() ?? "").Trim();
            var categoryTopics = (Request.Form["categoryTopics"].FirstOrDefault() ?? "").Trim();
            var topicFilter = (Request.Form["topic"].FirstOrDefault() ?? "").Trim();

            int pageSize = string.IsNullOrEmpty(length) ? 10 : Convert.ToInt32(length);
            int skip = string.IsNullOrEmpty(start) ? 0 : Convert.ToInt32(start);

            using var conn = new SqlConnection(_connectionString);

            var whereClauses = new List<string> { "1 = 1" };
            var parameters = new DynamicParameters();
            if (!string.IsNullOrEmpty(searchValue))
            {
                whereClauses.Add("(a.Title LIKE @Search OR w.WaveName LIKE @Search)");
                parameters.Add("Search", "%" + searchValue + "%");
            }
            if (int.TryParse(waveIdStr, out var waveIdVal) && waveIdVal > 0)
            {
                whereClauses.Add("a.WaveId = @WaveId");
                parameters.Add("WaveId", waveIdVal);
            }
            if (string.Equals(roleFilter, "Pharmacist", StringComparison.OrdinalIgnoreCase))
            {
                whereClauses.Add("ISNULL(a.PharmacistMaxScore, 0) > 0");
            }
            else if (string.Equals(roleFilter, "Assistant", StringComparison.OrdinalIgnoreCase))
            {
                whereClauses.Add("ISNULL(a.AssistantMaxScore, 0) > 0");
            }
            else if (string.Equals(roleFilter, "Both", StringComparison.OrdinalIgnoreCase))
            {
                whereClauses.Add("ISNULL(a.PharmacistMaxScore, 0) > 0 AND ISNULL(a.AssistantMaxScore, 0) > 0");
            }

            if (!string.IsNullOrEmpty(topicFilter))
            {
                whereClauses.Add("a.Title LIKE @TopicSearch");
                parameters.Add("TopicSearch", "%" + topicFilter + "%");
            }
            else if (!string.IsNullOrEmpty(categoryFilter))
            {
                var catConds = new List<string> { "a.Title LIKE @CatSearch" };
                parameters.Add("CatSearch", "%" + categoryFilter + "%");
                var tList = categoryTopics.Split("||", StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                for (int i = 0; i < tList.Count; i++)
                {
                    catConds.Add($"a.Title LIKE @CatTopic{i}");
                    parameters.Add($"CatTopic{i}", "%" + tList[i] + "%");
                }
                whereClauses.Add("(" + string.Join(" OR ", catConds) + ")");
            }

            string searchFilter = " WHERE " + string.Join(" AND ", whereClauses);

            string countQuery = $@"
                SELECT COUNT(1) 
                FROM dbo.Assignments a WITH (NOLOCK)
                INNER JOIN dbo.TrainingWaves w WITH (NOLOCK) ON a.WaveId = w.Id
                {searchFilter}";

            int recordsTotal = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM dbo.Assignments WITH (NOLOCK)");
            int recordsFiltered = await conn.ExecuteScalarAsync<int>(countQuery, parameters);

            string dataQuery = $@"
                SELECT a.Id, a.Title, w.WaveName, a.PharmacistMaxScore, a.AssistantMaxScore, 
                       a.ScheduledStartTime, a.ScheduledEndTime, a.CreatedAt
                FROM dbo.Assignments a WITH (NOLOCK)
                INNER JOIN dbo.TrainingWaves w WITH (NOLOCK) ON a.WaveId = w.Id
                {searchFilter}
                ORDER BY a.Id DESC
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY";

            parameters.Add("Skip", skip);
            parameters.Add("Take", pageSize);

            var list = await conn.QueryAsync<dynamic>(dataQuery, parameters);

            var result = list.Select(x => new {
                id = x.Id,
                title = x.Title,
                waveName = x.WaveName,
                pharmacistMaxScore = x.PharmacistMaxScore,
                assistantMaxScore = x.AssistantMaxScore,
                scheduledStartTime = x.ScheduledStartTime != null ? ((DateTime)x.ScheduledStartTime).ToString("yyyy-MM-dd HH:mm:ss") : null,
                scheduledEndTime = x.ScheduledEndTime != null ? ((DateTime)x.ScheduledEndTime).ToString("yyyy-MM-dd HH:mm:ss") : null,
                createdAt = x.CreatedAt != null ? ((DateTime)x.CreatedAt).ToString("yyyy-MM-dd HH:mm:ss") : null
            });

            return Json(new
            {
                draw = draw,
                recordsTotal = recordsTotal,
                recordsFiltered = recordsFiltered,
                data = result
            });
        }

        [HttpGet("Admin/GetAppCategories")]
        public async Task<IActionResult> GetAppCategories()
        {
            using var conn = new SqlConnection(_connectionString);
            var categories = await conn.QueryAsync<dynamic>("SELECT DISTINCT Categories AS categories, Groups AS groups, Subcategories AS subcategories FROM dbo.[App Categories ] WITH (NOLOCK) ORDER BY categories, groups, subcategories");
            return Json(categories);
        }

        private static async Task EnsureActiveIngredientOptionsTableAsync(SqlConnection conn)
        {
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.ActiveIngredientOptions', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.ActiveIngredientOptions (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Name NVARCHAR(200) NOT NULL,
                        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE UNIQUE INDEX UX_ActiveIngredientOptions_Name ON dbo.ActiveIngredientOptions(Name);
                END");
        }

        [HttpGet("Admin/SearchActiveIngredients")]
        public async Task<IActionResult> SearchActiveIngredients(string? q)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureActiveIngredientOptionsTableAsync(conn);

            string term = (q ?? "").Trim();
            var savedNames = (await conn.QueryAsync<string>(
                "SELECT Name FROM dbo.ActiveIngredientOptions WITH (NOLOCK) ORDER BY Name ASC")).ToList();

            var rawItemIngredients = (await conn.QueryAsync<string>(
                @"SELECT [Active Ingredient]
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Active Ingredient] IS NOT NULL AND LTRIM(RTRIM([Active Ingredient])) <> ''")).ToList();

            var ingredientMap = new Dictionary<string, (string DisplayName, bool IsSaved)>(StringComparer.OrdinalIgnoreCase);

            foreach (var s in savedNames)
            {
                var clean = (s ?? "").Trim().TrimEnd('.');
                if (clean.Length >= 2 && !ingredientMap.ContainsKey(clean))
                    ingredientMap[clean] = (clean, true);
            }

            char[] splitChars = new[] { ',', ';', '+', '/', '\r', '\n' };
            foreach (var raw in rawItemIngredients)
            {
                foreach (var part in raw.Split(splitChars, StringSplitOptions.RemoveEmptyEntries))
                {
                    var clean = part.Trim().TrimEnd('.');
                    if (clean.Length >= 2 && !ingredientMap.ContainsKey(clean))
                        ingredientMap[clean] = (clean, false);
                }
            }

            IEnumerable<(string DisplayName, bool IsSaved)> candidates = ingredientMap.Values;
            if (!string.IsNullOrEmpty(term))
            {
                candidates = candidates.Where(x => x.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            var results = candidates
                .Select(x => new
                {
                    name = x.DisplayName,
                    isSaved = x.IsSaved,
                    count = rawItemIngredients.Count(raw => raw.Contains(x.DisplayName, StringComparison.OrdinalIgnoreCase))
                })
                .OrderByDescending(x => x.isSaved)
                .ThenBy(x => string.IsNullOrEmpty(term) ? 0 : (x.name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                .ThenByDescending(x => x.count)
                .ThenBy(x => x.name)
                .Take(35)
                .ToList();

            return Json(results);
        }

        [HttpGet("Admin/GetActiveIngredientList")]
        public async Task<IActionResult> GetActiveIngredientList(string? q = null)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureActiveIngredientOptionsTableAsync(conn);

            string term = (q ?? "").Trim();
            var saved = (await conn.QueryAsync<dynamic>(
                string.IsNullOrEmpty(term)
                    ? "SELECT TOP 60 Id, Name FROM dbo.ActiveIngredientOptions WITH (NOLOCK) ORDER BY Name ASC"
                    : @"SELECT TOP 60 Id, Name FROM dbo.ActiveIngredientOptions WITH (NOLOCK)
                        WHERE Name LIKE @Search
                        ORDER BY CASE WHEN Name LIKE @StartsWith THEN 0 ELSE 1 END, Name ASC",
                new { Search = $"%{term}%", StartsWith = $"{term}%" })).ToList();

            var rawItemIngredients = (await conn.QueryAsync<string>(
                @"SELECT [Active Ingredient]
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Active Ingredient] IS NOT NULL AND LTRIM(RTRIM([Active Ingredient])) <> ''")).ToList();

            var list = saved.Select(x =>
            {
                string name = (string)x.Name;
                int count = rawItemIngredients.Count(raw => raw.Contains(name, StringComparison.OrdinalIgnoreCase));
                return new { id = (int)x.Id, name, count };
            }).ToList();

            return Json(list);
        }

        public class SaveActiveIngredientListRequest
        {
            public string? NamesText { get; set; }
        }

        [HttpPost("Admin/SaveActiveIngredientList")]
        public async Task<IActionResult> SaveActiveIngredientList([FromBody] SaveActiveIngredientListRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.NamesText))
                return Json(new { success = false, message = "يرجى إدخال مادة فعالة واحدة على الأقل." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureActiveIngredientOptionsTableAsync(conn);

            var existing = new HashSet<string>(
                await conn.QueryAsync<string>("SELECT Name FROM dbo.ActiveIngredientOptions WITH (NOLOCK)"),
                StringComparer.OrdinalIgnoreCase);

            var tokens = req.NamesText
                .Split(new[] { '\r', '\n', ',', ';', '،' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim().TrimEnd('.'))
                .Where(t => t.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int added = 0;
            foreach (var name in tokens)
            {
                if (existing.Contains(name)) continue;
                await conn.ExecuteAsync(
                    "INSERT INTO dbo.ActiveIngredientOptions (Name) VALUES (@Name)",
                    new { Name = name });
                existing.Add(name);
                added++;
            }

            return Json(new { success = true, added, message = added > 0 ? $"تمت إضافة {added} مادة فعالة للقائمة بنجاح." : "كل المواد المدخلة موجودة بالفعل." });
        }

        [HttpPost("Admin/UpdateActiveIngredientOption")]
        public async Task<IActionResult> UpdateActiveIngredientOption(int id, string name)
        {
            string clean = (name ?? "").Trim().TrimEnd('.');
            if (clean.Length < 2)
                return Json(new { success = false, message = "يرجى إدخال اسم صحيح." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureActiveIngredientOptionsTableAsync(conn);
            int dup = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM dbo.ActiveIngredientOptions WHERE Name = @Name AND Id <> @Id",
                new { Name = clean, Id = id });
            if (dup > 0)
                return Json(new { success = false, message = "هذا الاسم موجود بالفعل في القائمة." });

            await conn.ExecuteAsync("UPDATE dbo.ActiveIngredientOptions SET Name = @Name WHERE Id = @Id", new { Name = clean, Id = id });
            return Json(new { success = true, name = clean });
        }

        [HttpPost("Admin/DeleteActiveIngredientOption")]
        public async Task<IActionResult> DeleteActiveIngredientOption(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureActiveIngredientOptionsTableAsync(conn);
            await conn.ExecuteAsync("DELETE FROM dbo.ActiveIngredientOptions WHERE Id = @Id", new { Id = id });
            return Json(new { success = true });
        }

        [HttpGet("Admin/SearchDescriptionKeywords")]
        public async Task<IActionResult> SearchDescriptionKeywords(string? q)
        {
            using var conn = new SqlConnection(_connectionString);
            string term = (q ?? "").Trim();
            if (string.IsNullOrEmpty(term))
                return Json(new List<object>());

            int exactMatchCount = await conn.QuerySingleAsync<int>(
                @"SELECT COUNT(1) FROM dbo.Items WITH (NOLOCK)
                  WHERE ([Description] LIKE @Search OR [Description 2] LIKE @Search)",
                new { Search = $"%{term}%" });

            var sampleItems = (await conn.QueryAsync<dynamic>(
                @"SELECT TOP 15 [Description] AS Name
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Description] LIKE @Search OR [Description 2] LIKE @Search
                  ORDER BY CASE WHEN [Description] LIKE @StartsWith THEN 0 ELSE 1 END, [Description] ASC",
                new { Search = $"%{term}%", StartsWith = $"{term}%" })).ToList();

            var list = new List<object>
            {
                new { name = term, count = exactMatchCount, isKeyword = true }
            };
            foreach (var it in sampleItems)
            {
                string dName = ((string)(it.Name ?? "")).Trim();
                if (!string.IsNullOrEmpty(dName) && !string.Equals(dName, term, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new { name = dName, count = 1, isKeyword = false });
                }
            }
            return Json(list);
        }

        private static async Task EnsureProductFormOptionsTableAsync(SqlConnection conn)
        {
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.ProductFormOptions', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.ProductFormOptions (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Name NVARCHAR(200) NOT NULL,
                        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE UNIQUE INDEX UX_ProductFormOptions_Name ON dbo.ProductFormOptions(Name);
                END");
        }

        private static async Task SyncProductFormOptionsFromItemsAsync(SqlConnection conn)
        {
            await EnsureProductFormOptionsTableAsync(conn);
            await conn.ExecuteAsync(@"
                INSERT INTO dbo.ProductFormOptions (Name)
                SELECT MIN(CleanForm)
                FROM (
                    SELECT LTRIM(RTRIM([Form Type])) AS CleanForm
                    FROM dbo.Items WITH (NOLOCK)
                    WHERE [Form Type] IS NOT NULL
                ) src
                WHERE LEN(CleanForm) >= 2
                  AND LEN(CleanForm) <= 200
                  AND CleanForm NOT IN ('-', '--', 'N/A', 'NA', 'NULL', 'none')
                  AND NOT EXISTS (
                      SELECT 1
                      FROM dbo.ProductFormOptions p WITH (NOLOCK)
                      WHERE LOWER(LTRIM(RTRIM(p.Name))) = LOWER(src.CleanForm)
                  )
                GROUP BY LOWER(src.CleanForm);");
        }

        [HttpGet("Admin/SearchProductForms")]
        public async Task<IActionResult> SearchProductForms(string? q)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureProductFormOptionsTableAsync(conn);

            string term = (q ?? "").Trim();
            var savedNames = (await conn.QueryAsync<string>(
                "SELECT Name FROM dbo.ProductFormOptions WITH (NOLOCK) ORDER BY Name ASC")).ToList();

            var rawItemForms = (await conn.QueryAsync<string>(
                @"SELECT [Form Type]
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Form Type] IS NOT NULL AND LTRIM(RTRIM([Form Type])) <> ''")).ToList();

            var formMap = new Dictionary<string, (string DisplayName, bool IsSaved)>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in savedNames)
            {
                var clean = (s ?? "").Trim();
                if (clean.Length >= 2 && !formMap.ContainsKey(clean))
                    formMap[clean] = (clean, true);
            }

            char[] splitChars = new[] { ',', ';', '/', '\r', '\n' };
            foreach (var raw in rawItemForms)
            {
                var whole = raw.Trim();
                if (whole.Length >= 2 && !formMap.ContainsKey(whole))
                    formMap[whole] = (whole, false);

                foreach (var part in raw.Split(splitChars, StringSplitOptions.RemoveEmptyEntries))
                {
                    var clean = part.Trim();
                    if (clean.Length >= 2 && !formMap.ContainsKey(clean))
                        formMap[clean] = (clean, false);
                }
            }

            IEnumerable<(string DisplayName, bool IsSaved)> candidates = formMap.Values;
            if (!string.IsNullOrEmpty(term))
            {
                candidates = candidates.Where(x => x.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            var results = candidates
                .Select(x => new
                {
                    name = x.DisplayName,
                    isSaved = x.IsSaved,
                    count = rawItemForms.Count(raw => raw.Contains(x.DisplayName, StringComparison.OrdinalIgnoreCase))
                })
                .OrderByDescending(x => x.isSaved)
                .ThenBy(x => string.IsNullOrEmpty(term) ? 0 : (x.name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                .ThenByDescending(x => x.count)
                .ThenBy(x => x.name)
                .Take(35)
                .ToList();

            return Json(results);
        }

        [HttpGet("Admin/GetProductFormList")]
        public async Task<IActionResult> GetProductFormList(string? q = null)
        {
            using var conn = new SqlConnection(_connectionString);
            string term = (q ?? "").Trim();
            if (string.IsNullOrEmpty(term))
            {
                await SyncProductFormOptionsFromItemsAsync(conn);
            }
            else
            {
                await EnsureProductFormOptionsTableAsync(conn);
            }

            var saved = (await conn.QueryAsync<dynamic>(
                string.IsNullOrEmpty(term)
                    ? "SELECT Id, LTRIM(RTRIM(Name)) AS Name FROM dbo.ProductFormOptions WITH (NOLOCK) ORDER BY LTRIM(RTRIM(Name)) ASC"
                    : @"SELECT Id, LTRIM(RTRIM(Name)) AS Name FROM dbo.ProductFormOptions WITH (NOLOCK)
                        WHERE Name LIKE @Search
                        ORDER BY CASE WHEN LTRIM(RTRIM(Name)) LIKE @StartsWith THEN 0 ELSE 1 END, LTRIM(RTRIM(Name)) ASC",
                new { Search = $"%{term}%", StartsWith = $"{term}%" })).ToList();

            var groupedItemForms = (await conn.QueryAsync<(string FormName, int Cnt)>(
                @"SELECT LTRIM(RTRIM([Form Type])) AS FormName, COUNT(1) AS Cnt
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Form Type] IS NOT NULL AND LTRIM(RTRIM([Form Type])) <> ''
                  GROUP BY LTRIM(RTRIM([Form Type]))")).ToList();

            var exactCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groupedItemForms)
            {
                if (!string.IsNullOrEmpty(g.FormName))
                    exactCounts[g.FormName] = exactCounts.TryGetValue(g.FormName, out var prev) ? prev + g.Cnt : g.Cnt;
            }

            var list = saved.Select(x =>
            {
                string name = ((string)x.Name).Trim();
                int count = exactCounts.TryGetValue(name, out var exact)
                    ? exact
                    : groupedItemForms.Where(g => g.FormName.Contains(name, StringComparison.OrdinalIgnoreCase)).Sum(g => g.Cnt);
                return new { id = (int)x.Id, name, count };
            }).ToList();

            return Json(list);
        }

        [HttpPost("Admin/SaveProductFormList")]
        public async Task<IActionResult> SaveProductFormList([FromBody] SaveActiveIngredientListRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.NamesText))
                return Json(new { success = false, message = "يرجى إدخال شكل مستحضر واحد على الأقل." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureProductFormOptionsTableAsync(conn);

            var existing = new HashSet<string>(
                await conn.QueryAsync<string>("SELECT Name FROM dbo.ProductFormOptions WITH (NOLOCK)"),
                StringComparer.OrdinalIgnoreCase);

            var tokens = req.NamesText
                .Split(new[] { '\r', '\n', ',', ';', '،' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int added = 0;
            foreach (var name in tokens)
            {
                if (existing.Contains(name)) continue;
                await conn.ExecuteAsync("INSERT INTO dbo.ProductFormOptions (Name) VALUES (@Name)", new { Name = name });
                existing.Add(name);
                added++;
            }

            return Json(new { success = true, added, message = added > 0 ? $"تمت إضافة {added} شكل مستحضر للقائمة بنجاح." : "كل الأشكال المدخلة موجودة بالفعل." });
        }

        [HttpPost("Admin/UpdateProductFormOption")]
        public async Task<IActionResult> UpdateProductFormOption(int id, string name)
        {
            string clean = (name ?? "").Trim();
            if (clean.Length < 2)
                return Json(new { success = false, message = "يرجى إدخال اسم صحيح." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureProductFormOptionsTableAsync(conn);
            int dup = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM dbo.ProductFormOptions WHERE Name = @Name AND Id <> @Id",
                new { Name = clean, Id = id });
            if (dup > 0)
                return Json(new { success = false, message = "هذا الشكل موجود بالفعل في القائمة." });

            await conn.ExecuteAsync("UPDATE dbo.ProductFormOptions SET Name = @Name WHERE Id = @Id", new { Name = clean, Id = id });
            return Json(new { success = true, name = clean });
        }

        [HttpPost("Admin/DeleteProductFormOption")]
        public async Task<IActionResult> DeleteProductFormOption(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureProductFormOptionsTableAsync(conn);
            await conn.ExecuteAsync("DELETE FROM dbo.ProductFormOptions WHERE Id = @Id", new { Id = id });
            return Json(new { success = true });
        }

        private static async Task EnsureManufacturerOptionsTableAsync(SqlConnection conn, IDbTransaction? transaction = null)
        {
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.ManufacturerOptions', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.ManufacturerOptions (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Name NVARCHAR(200) NOT NULL,
                        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE UNIQUE INDEX UX_ManufacturerOptions_Name ON dbo.ManufacturerOptions(Name);

                    INSERT INTO dbo.ManufacturerOptions (Name)
                    SELECT DISTINCT LTRIM(RTRIM([Manufacturer Name]))
                    FROM dbo.Items WITH (NOLOCK)
                    WHERE [Manufacturer Name] IS NOT NULL
                      AND LEN(LTRIM(RTRIM([Manufacturer Name]))) BETWEEN 2 AND 200;
                END", transaction: transaction);
        }

        [HttpGet("Admin/SearchManufacturers")]
        public async Task<IActionResult> SearchManufacturers(string? q)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureManufacturerOptionsTableAsync(conn);

            string term = (q ?? "").Trim();
            var savedNames = (await conn.QueryAsync<string>(
                "SELECT Name FROM dbo.ManufacturerOptions WITH (NOLOCK) ORDER BY Name ASC")).ToList();

            var rawItemMfrs = (await conn.QueryAsync<string>(
                @"SELECT [Manufacturer Name]
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Manufacturer Name] IS NOT NULL AND LTRIM(RTRIM([Manufacturer Name])) <> ''")).ToList();

            var mfrMap = new Dictionary<string, (string DisplayName, bool IsSaved)>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in savedNames)
            {
                var clean = (s ?? "").Trim();
                if (clean.Length >= 2 && !mfrMap.ContainsKey(clean))
                    mfrMap[clean] = (clean, true);
            }

            foreach (var raw in rawItemMfrs)
            {
                var whole = raw.Trim();
                if (whole.Length >= 2 && !mfrMap.ContainsKey(whole))
                    mfrMap[whole] = (whole, false);
            }

            IEnumerable<(string DisplayName, bool IsSaved)> candidates = mfrMap.Values;
            if (!string.IsNullOrEmpty(term))
            {
                candidates = candidates.Where(x => x.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            var results = candidates
                .Select(x => new
                {
                    name = x.DisplayName,
                    isSaved = x.IsSaved,
                    count = rawItemMfrs.Count(raw => raw.Contains(x.DisplayName, StringComparison.OrdinalIgnoreCase))
                })
                .OrderByDescending(x => x.isSaved)
                .ThenBy(x => string.IsNullOrEmpty(term) ? 0 : (x.name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
                .ThenByDescending(x => x.count)
                .ThenBy(x => x.name)
                .Take(35)
                .ToList();

            return Json(results);
        }

        [HttpGet("Admin/GetManufacturerList")]
        public async Task<IActionResult> GetManufacturerList(string? q = null)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureManufacturerOptionsTableAsync(conn);

            string term = (q ?? "").Trim();
            var saved = (await conn.QueryAsync<dynamic>(
                string.IsNullOrEmpty(term)
                    ? "SELECT TOP 60 Id, Name FROM dbo.ManufacturerOptions WITH (NOLOCK) ORDER BY Name ASC"
                    : @"SELECT TOP 60 Id, Name FROM dbo.ManufacturerOptions WITH (NOLOCK)
                        WHERE Name LIKE @Search
                        ORDER BY CASE WHEN Name LIKE @StartsWith THEN 0 ELSE 1 END, Name ASC",
                new { Search = $"%{term}%", StartsWith = $"{term}%" })).ToList();

            var rawItemMfrs = (await conn.QueryAsync<string>(
                @"SELECT [Manufacturer Name]
                  FROM dbo.Items WITH (NOLOCK)
                  WHERE [Manufacturer Name] IS NOT NULL AND LTRIM(RTRIM([Manufacturer Name])) <> ''")).ToList();

            var list = saved.Select(x =>
            {
                string name = (string)x.Name;
                int count = rawItemMfrs.Count(raw => raw.Contains(name, StringComparison.OrdinalIgnoreCase));
                return new { id = (int)x.Id, name, count };
            }).ToList();

            return Json(list);
        }

        [HttpPost("Admin/SaveManufacturerList")]
        public async Task<IActionResult> SaveManufacturerList([FromBody] SaveActiveIngredientListRequest req)
        {
            if (req == null || string.IsNullOrWhiteSpace(req.NamesText))
                return Json(new { success = false, message = "يرجى إدخال اسم شركة واحد على الأقل." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureManufacturerOptionsTableAsync(conn);

            var existing = new HashSet<string>(
                await conn.QueryAsync<string>("SELECT Name FROM dbo.ManufacturerOptions WITH (NOLOCK)"),
                StringComparer.OrdinalIgnoreCase);

            var tokens = req.NamesText
                .Split(new[] { '\r', '\n', ',', ';', '،' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            int added = 0;
            foreach (var name in tokens)
            {
                if (existing.Contains(name)) continue;
                await conn.ExecuteAsync("INSERT INTO dbo.ManufacturerOptions (Name) VALUES (@Name)", new { Name = name });
                existing.Add(name);
                added++;
            }

            return Json(new { success = true, added, message = added > 0 ? $"تمت إضافة {added} شركة للقائمة بنجاح." : "كل الشركات المدخلة موجودة بالفعل." });
        }

        [HttpPost("Admin/UpdateManufacturerOption")]
        public async Task<IActionResult> UpdateManufacturerOption(int id, string name)
        {
            string clean = (name ?? "").Trim();
            if (clean.Length < 2)
                return Json(new { success = false, message = "يرجى إدخال اسم صحيح." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureManufacturerOptionsTableAsync(conn);
            int dup = await conn.ExecuteScalarAsync<int>(
                "SELECT COUNT(1) FROM dbo.ManufacturerOptions WHERE Name = @Name AND Id <> @Id",
                new { Name = clean, Id = id });
            if (dup > 0)
                return Json(new { success = false, message = "هذه الشركة موجودة بالفعل في القائمة." });

            await conn.ExecuteAsync("UPDATE dbo.ManufacturerOptions SET Name = @Name WHERE Id = @Id", new { Name = clean, Id = id });
            return Json(new { success = true, name = clean });
        }

        [HttpPost("Admin/DeleteManufacturerOption")]
        public async Task<IActionResult> DeleteManufacturerOption(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureManufacturerOptionsTableAsync(conn);
            await conn.ExecuteAsync("DELETE FROM dbo.ManufacturerOptions WHERE Id = @Id", new { Id = id });
            return Json(new { success = true });
        }

        [HttpGet("Admin/SearchItemColumnValues")]
        public async Task<IActionResult> SearchItemColumnValues(string col, string? q)
        {
            string normalizedCol = (col ?? "").Trim();
            if (string.Equals(normalizedCol, "activeIngredient", StringComparison.OrdinalIgnoreCase))
            {
                return await SearchActiveIngredients(q);
            }
            if (string.Equals(normalizedCol, "productForm", StringComparison.OrdinalIgnoreCase))
            {
                return await SearchProductForms(q);
            }

            string? sqlColumn = normalizedCol switch
            {
                "manufacturerName" => "[Manufacturer Name]",
                "productForm" => "[Form Type]",
                "howToUse" => "[Original Vendor Item No_]",
                "keyFeature" => "[Block Reason]",
                "description" => "[Description]",
                "itemDefinition" => "[Item Definition]",
                _ => null
            };

            if (sqlColumn == null)
                return Json(Array.Empty<object>());

            using var conn = new SqlConnection(_connectionString);
            string term = (q ?? "").Trim();
            string sql = string.IsNullOrEmpty(term)
                ? $@"SELECT TOP 35 LTRIM(RTRIM({sqlColumn})) AS Name, COUNT(1) AS ItemCount
                     FROM dbo.Items WITH (NOLOCK)
                     WHERE {sqlColumn} IS NOT NULL AND LTRIM(RTRIM({sqlColumn})) <> ''
                     GROUP BY LTRIM(RTRIM({sqlColumn}))
                     ORDER BY COUNT(1) DESC, LTRIM(RTRIM({sqlColumn})) ASC"
                : $@"SELECT TOP 35 LTRIM(RTRIM({sqlColumn})) AS Name, COUNT(1) AS ItemCount
                     FROM dbo.Items WITH (NOLOCK)
                     WHERE {sqlColumn} IS NOT NULL AND LTRIM(RTRIM({sqlColumn})) <> ''
                       AND {sqlColumn} LIKE @Search
                     GROUP BY LTRIM(RTRIM({sqlColumn}))
                     ORDER BY CASE WHEN LTRIM(RTRIM({sqlColumn})) LIKE @StartsWith THEN 0 ELSE 1 END,
                              COUNT(1) DESC, LTRIM(RTRIM({sqlColumn})) ASC";

            var rows = await conn.QueryAsync<dynamic>(sql, new { Search = $"%{term}%", StartsWith = $"{term}%" });
            return Json(rows.Select(x => new { name = (string)x.Name, count = (int)x.ItemCount, isSaved = false }));
        }

        [HttpGet("Admin/SearchItems")]
        [Authorize]
        public async Task<IActionResult> SearchItems(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return Json(new List<object>());
            using var conn = new SqlConnection(_connectionString);
            var items = await conn.QueryAsync<dynamic>("dbo.sp_GetItemsForSearch", new { SearchQuery = q }, commandType: CommandType.StoredProcedure);
            
            var result = items.Select(x => new {
                itemCode = x.ItemCode,
                description = x.Description,
                descriptionAr = x.DescriptionAr,
                category = x.Category,
                group = x.Group,
                subcategory = x.Subcategory,
                itemDefinition = x.ItemDefinition,
                activeIngredient = x.ActiveIngredient,
                manufacturerName = x.ManufacturerName,
                productForm = x.ProductForm,
                howToUse = x.HowToUse,
                keyFeature = x.KeyFeature,
                unitPrice = x.UnitPrice
            });
            
            return Json(result);
        }

        private static async Task PersistCriteriaOptionsToMasterListsAsync(SqlConnection conn, System.Data.Common.DbTransaction transaction, IEnumerable<CreateAssignmentQuestionDto>? questions)
        {
            if (questions == null) return;
            var ingTokens = questions
                .Where(q => !string.IsNullOrWhiteSpace(q.CriteriaActiveIngredient))
                .SelectMany(q => q.CriteriaActiveIngredient!.Split("||", StringSplitOptions.RemoveEmptyEntries))
                .Select(s => s.Trim().TrimEnd('.'))
                .Where(s => s.Length >= 2 && s.Length <= 200)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var ing in ingTokens)
            {
                await conn.ExecuteAsync(
                    "IF NOT EXISTS (SELECT 1 FROM dbo.ActiveIngredientOptions WHERE Name = @Name) INSERT INTO dbo.ActiveIngredientOptions (Name) VALUES (@Name)",
                    new { Name = ing }, transaction: transaction);
            }

            var formTokens = questions
                .Where(q => !string.IsNullOrWhiteSpace(q.CriteriaProductForm))
                .SelectMany(q => q.CriteriaProductForm!.Split("||", StringSplitOptions.RemoveEmptyEntries))
                .Select(s => s.Trim())
                .Where(s => s.Length >= 2 && s.Length <= 200)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var form in formTokens)
            {
                await conn.ExecuteAsync(
                    "IF NOT EXISTS (SELECT 1 FROM dbo.ProductFormOptions WHERE Name = @Name) INSERT INTO dbo.ProductFormOptions (Name) VALUES (@Name)",
                    new { Name = form }, transaction: transaction);
            }

            await EnsureManufacturerOptionsTableAsync(conn, transaction);
            var mfrTokens = questions
                .Where(q => !string.IsNullOrWhiteSpace(q.CriteriaManufacturer))
                .SelectMany(q => q.CriteriaManufacturer!.Split("||", StringSplitOptions.RemoveEmptyEntries))
                .Select(s => s.Trim())
                .Where(s => s.Length >= 2 && s.Length <= 200)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var mfr in mfrTokens)
            {
                await conn.ExecuteAsync(
                    "IF NOT EXISTS (SELECT 1 FROM dbo.ManufacturerOptions WHERE Name = @Name) INSERT INTO dbo.ManufacturerOptions (Name) VALUES (@Name)",
                    new { Name = mfr }, transaction: transaction);
            }
        }

        [HttpGet("Admin/GetAssignmentRoles")]
        public async Task<IActionResult> GetAssignmentRoles()
        {
            using var conn = new SqlConnection(_connectionString);
            var roles = (await conn.QueryAsync<string>(@"
                SELECT Name
                FROM dbo.AspNetRoles WITH (NOLOCK)
                WHERE LOWER(Name) <> 'admin'
                ORDER BY CASE WHEN LOWER(Name) = 'pharmacist' THEN 0 WHEN LOWER(Name) = 'assistant' THEN 1 ELSE 2 END, Name ASC"))
                .ToList();
            return Json(roles);
        }

        [HttpPost("Admin/CreateAssignment")]
        public async Task<IActionResult> CreateAssignment([FromBody] CreateAssignmentDto model)
        {
            if (model == null || string.IsNullOrWhiteSpace(model.Title) || model.WaveId <= 0)
            {
                return Json(new { success = false, message = "Invalid data. Please fill required fields." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            using var transaction = conn.BeginTransaction();
            try
            {
                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Assignments') AND name = 'TargetRoleScoresJson')
                        ALTER TABLE dbo.Assignments ADD TargetRoleScoresJson NVARCHAR(MAX) NULL;
                ", transaction: transaction);

                // Insert Assignment
                string insertAssignSql = @"
                    INSERT INTO dbo.Assignments (Title, WaveId, PharmacistMaxScore, AssistantMaxScore, TargetRoleScoresJson, ScheduledStartTime, ScheduledEndTime, CreatedAt)
                    OUTPUT INSERTED.Id
                    VALUES (@Title, @WaveId, @PharmacistMaxScore, @AssistantMaxScore, @TargetRoleScoresJson, @ScheduledStartTime, @ScheduledEndTime, GETDATE());";

                int assignmentId = await conn.QuerySingleAsync<int>(insertAssignSql, new
                {
                    model.Title,
                    model.WaveId,
                    model.PharmacistMaxScore,
                    model.AssistantMaxScore,
                    model.TargetRoleScoresJson,
                    model.ScheduledStartTime,
                    model.ScheduledEndTime
                }, transaction: transaction);

                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Assignments') AND name = 'TargetRoleScoresJson')
                        ALTER TABLE dbo.Assignments ADD TargetRoleScoresJson NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CustomPrompt')
                        ALTER TABLE dbo.AssignmentQuestions ADD CustomPrompt NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN CorrectItemNo NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN ItemDefinition NVARCHAR(MAX) NULL;
                ", transaction: transaction);

                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CriteriaDescription')
                        ALTER TABLE dbo.AssignmentQuestions ADD CriteriaDescription NVARCHAR(MAX) NULL;
                ", transaction: transaction);

                // Insert Questions
                if (model.Questions != null && model.Questions.Any())
                {
                    string insertQuestionSql = @"
                        INSERT INTO dbo.AssignmentQuestions (
                            AssignmentId, QuestionType, TargetRole, Points, CategoryName, GroupName, SubcategoryName, 
                            RequiredItemsCount, ItemDefinition, CorrectItemNo,
                            CriteriaActiveIngredient, CriteriaDescription, CriteriaManufacturer, CriteriaProductForm, 
                            CriteriaPriceMin, CriteriaPriceMax, CriteriaPriceOp, CriteriaKeyFeature, CriteriaHowToUse,
                            CustomPrompt
                        ) VALUES (
                            @AssignmentId, @QuestionType, @TargetRole, @Points, @CategoryName, @GroupName, @SubcategoryName, 
                            @RequiredItemsCount, @ItemDefinition, @CorrectItemNo,
                            @CriteriaActiveIngredient, @CriteriaDescription, @CriteriaManufacturer, @CriteriaProductForm, 
                            @CriteriaPriceMin, @CriteriaPriceMax, @CriteriaPriceOp, @CriteriaKeyFeature, @CriteriaHowToUse,
                            @CustomPrompt
                        );";

                    foreach (var q in model.Questions)
                    {
                        await conn.ExecuteAsync(insertQuestionSql, new
                        {
                            AssignmentId = assignmentId,
                            q.QuestionType,
                            q.TargetRole,
                            q.Points,
                            q.CategoryName,
                            q.GroupName,
                            q.SubcategoryName,
                            q.RequiredItemsCount,
                            q.ItemDefinition,
                            CorrectItemNo = string.IsNullOrWhiteSpace(q.CorrectItemNo) ? null : q.CorrectItemNo.Trim(),
                            CriteriaActiveIngredient = string.IsNullOrWhiteSpace(q.CriteriaActiveIngredient) ? null : q.CriteriaActiveIngredient.Trim(),
                            CriteriaDescription = string.IsNullOrWhiteSpace(q.CriteriaDescription) ? null : q.CriteriaDescription.Trim(),
                            CriteriaManufacturer = string.IsNullOrWhiteSpace(q.CriteriaManufacturer) ? null : q.CriteriaManufacturer.Trim(),
                            CriteriaProductForm = string.IsNullOrWhiteSpace(q.CriteriaProductForm) ? null : q.CriteriaProductForm.Trim(),
                            q.CriteriaPriceMin,
                            q.CriteriaPriceMax,
                            CriteriaPriceOp = string.IsNullOrWhiteSpace(q.CriteriaPriceOp) ? null : q.CriteriaPriceOp.Trim(),
                            CriteriaKeyFeature = string.IsNullOrWhiteSpace(q.CriteriaKeyFeature) ? null : q.CriteriaKeyFeature.Trim(),
                            CriteriaHowToUse = string.IsNullOrWhiteSpace(q.CriteriaHowToUse) ? null : q.CriteriaHowToUse.Trim(),
                            CustomPrompt = string.IsNullOrWhiteSpace(q.CustomPrompt) ? null : q.CustomPrompt.Trim()
                        }, transaction: transaction);
                    }
                }

                await PersistCriteriaOptionsToMasterListsAsync(conn, transaction, model.Questions);
                transaction.Commit();
                return Json(new { success = true, message = "Assignment created successfully!" });
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost("Admin/DeleteAssignment/{id}")]
        public async Task<IActionResult> DeleteAssignment(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            try
            {
                await conn.ExecuteAsync(@"
                    DELETE ans FROM dbo.StudentAssignmentAnswers ans
                    INNER JOIN dbo.AssignmentQuestions q ON ans.QuestionId = q.Id
                    WHERE q.AssignmentId = @Id;
                    DELETE FROM dbo.StudentAssignmentAttempts WHERE AssignmentId = @Id;
                    DELETE FROM dbo.AssignmentQuestions WHERE AssignmentId = @Id;
                    DELETE FROM dbo.Assignments WHERE Id = @Id;", new { Id = id });
                return Json(new { success = true, message = "Assignment deleted successfully." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet("Admin/GetAssignmentQuestions/{id}")]
        public async Task<IActionResult> GetAssignmentQuestions(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            try
            {
                var sql = "SELECT * FROM dbo.AssignmentQuestions WHERE AssignmentId = @AssignmentId";
                var questions = (await conn.QueryAsync<dynamic>(sql, new { AssignmentId = id })).ToList();
                return Json(questions);
            }
            catch (Exception ex)
            {
                return BadRequest("Error: " + ex.Message);
            }
        }

        [HttpGet("Admin/GetAssignmentDetails/{id}")]
        public async Task<IActionResult> GetAssignmentDetails(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            try
            {
                var assignSql = "SELECT * FROM dbo.Assignments WHERE Id = @Id";
                var assignment = await conn.QueryFirstOrDefaultAsync<dynamic>(assignSql, new { Id = id });
                if (assignment == null)
                {
                    return Json(new { success = false, message = "Assignment not found." });
                }

                var qSql = "SELECT * FROM dbo.AssignmentQuestions WHERE AssignmentId = @AssignmentId ORDER BY Id ASC";
                var questions = (await conn.QueryAsync<dynamic>(qSql, new { AssignmentId = id })).ToList();

                return Json(new
                {
                    success = true,
                    assignment = new
                    {
                        id = assignment.Id,
                        title = assignment.Title,
                        waveId = assignment.WaveId,
                        pharmacistMaxScore = assignment.PharmacistMaxScore,
                        assistantMaxScore = assignment.AssistantMaxScore,
                        targetRoleScoresJson = ((IDictionary<string, object>)assignment).ContainsKey("TargetRoleScoresJson") ? assignment.TargetRoleScoresJson : null,
                        scheduledStartTime = assignment.ScheduledStartTime != null ? ((DateTime)assignment.ScheduledStartTime).ToString("yyyy-MM-ddTHH:mm") : null,
                        scheduledEndTime = assignment.ScheduledEndTime != null ? ((DateTime)assignment.ScheduledEndTime).ToString("yyyy-MM-ddTHH:mm") : null
                    },
                    questions = questions
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpPost("Admin/UpdateAssignment")]
        public async Task<IActionResult> UpdateAssignment([FromBody] UpdateAssignmentDto model)
        {
            if (model == null || model.Id <= 0 || string.IsNullOrWhiteSpace(model.Title) || model.WaveId <= 0)
            {
                return Json(new { success = false, message = "Invalid data. Please fill required fields." });
            }

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            using var transaction = conn.BeginTransaction();
            try
            {
                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Assignments') AND name = 'TargetRoleScoresJson')
                        ALTER TABLE dbo.Assignments ADD TargetRoleScoresJson NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CustomPrompt')
                        ALTER TABLE dbo.AssignmentQuestions ADD CustomPrompt NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CriteriaDescription')
                        ALTER TABLE dbo.AssignmentQuestions ADD CriteriaDescription NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN CorrectItemNo NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN ItemDefinition NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN CriteriaActiveIngredient NVARCHAR(MAX) NULL;
                ", transaction: transaction);

                // Update Assignment Header
                string updateAssignSql = @"
                    UPDATE dbo.Assignments 
                    SET Title = @Title,
                        WaveId = @WaveId,
                        PharmacistMaxScore = @PharmacistMaxScore,
                        AssistantMaxScore = @AssistantMaxScore,
                        TargetRoleScoresJson = @TargetRoleScoresJson,
                        ScheduledStartTime = @ScheduledStartTime,
                        ScheduledEndTime = @ScheduledEndTime
                    WHERE Id = @Id;";

                await conn.ExecuteAsync(updateAssignSql, new
                {
                    model.Id,
                    model.Title,
                    model.WaveId,
                    model.PharmacistMaxScore,
                    model.AssistantMaxScore,
                    model.TargetRoleScoresJson,
                    model.ScheduledStartTime,
                    model.ScheduledEndTime
                }, transaction: transaction);

                var existingIds = (await conn.QueryAsync<int>(
                    "SELECT Id FROM dbo.AssignmentQuestions WHERE AssignmentId = @AssignmentId",
                    new { AssignmentId = model.Id },
                    transaction: transaction)).ToHashSet();

                var incomingQuestions = model.Questions ?? new List<CreateAssignmentQuestionDto>();
                var keptIds = incomingQuestions
                    .Where(q => q.Id.HasValue && q.Id.Value > 0 && existingIds.Contains(q.Id.Value))
                    .Select(q => q.Id!.Value)
                    .ToHashSet();

                var removedIds = existingIds.Where(id => !keptIds.Contains(id)).ToList();
                if (removedIds.Any())
                {
                    await conn.ExecuteAsync(
                        "DELETE FROM dbo.StudentAssignmentAnswers WHERE QuestionId IN @RemovedIds",
                        new { RemovedIds = removedIds },
                        transaction: transaction);
                    await conn.ExecuteAsync(
                        "DELETE FROM dbo.AssignmentQuestions WHERE Id IN @RemovedIds AND AssignmentId = @AssignmentId",
                        new { RemovedIds = removedIds, AssignmentId = model.Id },
                        transaction: transaction);
                }

                string updateQuestionSql = @"
                    UPDATE dbo.AssignmentQuestions
                    SET QuestionType = @QuestionType,
                        TargetRole = @TargetRole,
                        Points = @Points,
                        CategoryName = @CategoryName,
                        GroupName = @GroupName,
                        SubcategoryName = @SubcategoryName,
                        RequiredItemsCount = @RequiredItemsCount,
                        ItemDefinition = @ItemDefinition,
                        CorrectItemNo = @CorrectItemNo,
                        CriteriaActiveIngredient = @CriteriaActiveIngredient,
                        CriteriaDescription = @CriteriaDescription,
                        CriteriaManufacturer = @CriteriaManufacturer,
                        CriteriaProductForm = @CriteriaProductForm,
                        CriteriaPriceMin = @CriteriaPriceMin,
                        CriteriaPriceMax = @CriteriaPriceMax,
                        CriteriaPriceOp = @CriteriaPriceOp,
                        CriteriaKeyFeature = @CriteriaKeyFeature,
                        CriteriaHowToUse = @CriteriaHowToUse,
                        CustomPrompt = @CustomPrompt
                    WHERE Id = @Id AND AssignmentId = @AssignmentId;";

                string insertQuestionSql = @"
                    INSERT INTO dbo.AssignmentQuestions (
                        AssignmentId, QuestionType, TargetRole, Points, CategoryName, GroupName, SubcategoryName, 
                        RequiredItemsCount, ItemDefinition, CorrectItemNo,
                        CriteriaActiveIngredient, CriteriaDescription, CriteriaManufacturer, CriteriaProductForm, 
                        CriteriaPriceMin, CriteriaPriceMax, CriteriaPriceOp, CriteriaKeyFeature, CriteriaHowToUse,
                        CustomPrompt
                    ) VALUES (
                        @AssignmentId, @QuestionType, @TargetRole, @Points, @CategoryName, @GroupName, @SubcategoryName, 
                        @RequiredItemsCount, @ItemDefinition, @CorrectItemNo,
                        @CriteriaActiveIngredient, @CriteriaDescription, @CriteriaManufacturer, @CriteriaProductForm, 
                        @CriteriaPriceMin, @CriteriaPriceMax, @CriteriaPriceOp, @CriteriaKeyFeature, @CriteriaHowToUse,
                        @CustomPrompt
                    );";

                foreach (var q in incomingQuestions)
                {
                    var qParams = new
                    {
                        Id = q.Id ?? 0,
                        AssignmentId = model.Id,
                        q.QuestionType,
                        q.TargetRole,
                        q.Points,
                        q.CategoryName,
                        q.GroupName,
                        q.SubcategoryName,
                        q.RequiredItemsCount,
                        q.ItemDefinition,
                        CorrectItemNo = string.IsNullOrWhiteSpace(q.CorrectItemNo) ? null : q.CorrectItemNo.Trim(),
                        CriteriaActiveIngredient = string.IsNullOrWhiteSpace(q.CriteriaActiveIngredient) ? null : q.CriteriaActiveIngredient.Trim(),
                        CriteriaDescription = string.IsNullOrWhiteSpace(q.CriteriaDescription) ? null : q.CriteriaDescription.Trim(),
                        CriteriaManufacturer = string.IsNullOrWhiteSpace(q.CriteriaManufacturer) ? null : q.CriteriaManufacturer.Trim(),
                        CriteriaProductForm = string.IsNullOrWhiteSpace(q.CriteriaProductForm) ? null : q.CriteriaProductForm.Trim(),
                        q.CriteriaPriceMin,
                        q.CriteriaPriceMax,
                        CriteriaPriceOp = string.IsNullOrWhiteSpace(q.CriteriaPriceOp) ? null : q.CriteriaPriceOp.Trim(),
                        CriteriaKeyFeature = string.IsNullOrWhiteSpace(q.CriteriaKeyFeature) ? null : q.CriteriaKeyFeature.Trim(),
                        CriteriaHowToUse = string.IsNullOrWhiteSpace(q.CriteriaHowToUse) ? null : q.CriteriaHowToUse.Trim(),
                        CustomPrompt = string.IsNullOrWhiteSpace(q.CustomPrompt) ? null : q.CustomPrompt.Trim()
                    };

                    if (q.Id.HasValue && q.Id.Value > 0 && keptIds.Contains(q.Id.Value))
                    {
                        await conn.ExecuteAsync(updateQuestionSql, qParams, transaction: transaction);
                    }
                    else
                    {
                        await conn.ExecuteAsync(insertQuestionSql, qParams, transaction: transaction);
                    }
                }

                await PersistCriteriaOptionsToMasterListsAsync(conn, transaction, incomingQuestions);
                transaction.Commit();

                try
                {
                    var completedAttemptIds = (await conn.QueryAsync<int>(
                        "SELECT Id FROM dbo.StudentAssignmentAttempts WHERE AssignmentId = @AssignmentId AND Status = 'Completed'",
                        new { AssignmentId = model.Id })).ToList();
                    foreach (var attId in completedAttemptIds)
                    {
                        await conn.ExecuteAsync("dbo.sp_GradeAssignmentAttempt",
                            new { AttemptId = attId },
                            commandType: CommandType.StoredProcedure);
                    }
                }
                catch { }

                return Json(new { success = true, message = "Assignment updated and existing submissions re-evaluated successfully!" });
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        private async Task SyncSupervisorBranchesForRoleAsync(SqlConnection conn, string userId, string? newRoleName)
        {
            if (string.IsNullOrWhiteSpace(userId)) return;

            bool isSupervisor = !string.IsNullOrWhiteSpace(newRoleName) &&
                string.Equals(newRoleName.Trim(), "Branch Supervisor", StringComparison.OrdinalIgnoreCase);

            if (isSupervisor)
            {
                int? primaryBranchId = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT BranchId FROM AspNetUsers WHERE Id = @UserId",
                    new { UserId = userId });

                if (primaryBranchId.HasValue && primaryBranchId.Value > 0)
                {
                    await conn.ExecuteAsync(@"
                        IF NOT EXISTS (SELECT 1 FROM SupervisorBranches WHERE UserId = @UserId AND BranchId = @BranchId)
                        BEGIN
                            INSERT INTO SupervisorBranches (UserId, BranchId) VALUES (@UserId, @BranchId)
                        END",
                        new { UserId = userId, BranchId = primaryBranchId.Value });
                }
            }
            else
            {
                await conn.ExecuteAsync(
                    "DELETE FROM SupervisorBranches WHERE UserId = @UserId",
                    new { UserId = userId });
            }
        }

        [HttpGet]
        public async Task<IActionResult> BranchSupervisors()
        {
            using var conn = new SqlConnection(_connectionString);
            
            var supervisorsSql = @"
                SELECT DISTINCT
                    u.Id as UserId, u.FullName, u.UserName, u.UserCode, u.Email, u.BranchId,
                    b.BranchName as MainBranchName,
                    ISNULL((
                        SELECT TOP 1 r2.Name
                        FROM AspNetUserRoles ur2
                        JOIN AspNetRoles r2 ON ur2.RoleId = r2.Id
                        WHERE ur2.UserId = u.Id
                        ORDER BY CASE WHEN r2.Name = 'Branch Supervisor' THEN 0 ELSE 1 END
                    ), 'User') AS RoleName
                FROM AspNetUsers u
                LEFT JOIN Branches b ON u.BranchId = b.Id
                JOIN AspNetUserRoles ur ON u.Id = ur.UserId
                JOIN AspNetRoles r ON ur.RoleId = r.Id
                WHERE r.Name = 'Branch Supervisor' OR u.Id IN (SELECT UserId FROM SupervisorBranches)
                ORDER BY u.FullName, u.UserName";

            var supervisors = (await conn.QueryAsync<dynamic>(supervisorsSql)).ToList();
            var branches = (await conn.QueryAsync<BranchDto>("SELECT Id, BranchName, BranchCode, IsActive FROM Branches WHERE IsActive = 1 ORDER BY BranchName")).ToList();

            var mappings = (await conn.QueryAsync<dynamic>("SELECT UserId, BranchId FROM SupervisorBranches")).ToList();
            var mappingsGrouped = mappings.GroupBy(m => (string)m.UserId).ToDictionary(g => g.Key, g => g.Select(x => (int)x.BranchId).ToList());

            var viewModelList = new List<BranchSupervisorViewModel>();
            foreach (var sup in supervisors)
            {
                string uId = (string)sup.UserId;
                string fn = (string)(sup.FullName ?? "");
                string un = (string)(sup.UserName ?? "");
                string uc = (string)(sup.UserCode ?? "");
                string em = (string)(sup.Email ?? "");
                string rn = (string)(sup.RoleName ?? "User");
                
                string displayName = !string.IsNullOrWhiteSpace(fn) ? fn : (!string.IsNullOrWhiteSpace(un) ? un : (!string.IsNullOrWhiteSpace(uc) ? uc : em));

                var assignedIds = mappingsGrouped.ContainsKey(uId) ? mappingsGrouped[uId] : new List<int>();
                var assignedNames = branches.Where(b => int.TryParse(b.Id, out int bId) && assignedIds.Contains(bId)).Select(b => b.BranchName).ToList();

                viewModelList.Add(new BranchSupervisorViewModel
                {
                    UserId = uId,
                    FullName = displayName,
                    UserCode = uc,
                    Email = em,
                    RoleName = rn,
                    MainBranchName = (string)(sup.MainBranchName ?? "N/A"),
                    AssignedBranchIds = assignedIds,
                    AssignedBranchNames = assignedNames
                });
            }

            ViewBag.AllBranches = branches;
            
            var allCandidateUsers = (await conn.QueryAsync<dynamic>(@"
                SELECT DISTINCT
                    u.Id as UserId, u.FullName, u.UserName, u.UserCode, u.Email,
                    ISNULL(r.Name, 'User') as RoleName,
                    u.BranchId
                FROM AspNetUsers u
                LEFT JOIN AspNetUserRoles ur ON u.Id = ur.UserId
                LEFT JOIN AspNetRoles r ON ur.RoleId = r.Id
                WHERE ISNULL(u.IsActive, 1) = 1
                ORDER BY u.FullName, u.UserName"))
                .OrderBy(u => string.Equals((string)(u.RoleName ?? ""), "Branch Supervisor", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToList();

            ViewBag.AllSupervisors = allCandidateUsers;
            ViewBag.AllSupervisorUsers = allCandidateUsers;

            return View(viewModelList);
        }

        [HttpGet]
        public async Task<IActionResult> GetSupervisorBranches(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Json(new { success = false, message = "UserId is required." });

            using var conn = new SqlConnection(_connectionString);
            var branchIds = (await conn.QueryAsync<int>(
                "SELECT BranchId FROM SupervisorBranches WHERE UserId = @UserId",
                new { UserId = userId })).ToList();

            var userRow = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT u.BranchId,
                       (SELECT TOP 1 r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON ur.RoleId = r.Id WHERE ur.UserId = u.Id) AS RoleName
                FROM AspNetUsers u
                WHERE u.Id = @UserId",
                new { UserId = userId });

            int? primaryBranchId = userRow?.BranchId != null ? (int?)userRow.BranchId : null;
            if (!branchIds.Any() && primaryBranchId.HasValue && primaryBranchId.Value > 0)
            {
                branchIds.Add(primaryBranchId.Value);
            }

            return Json(new
            {
                success = true,
                branchIds,
                primaryBranchId,
                roleName = (string)(userRow?.RoleName ?? "User")
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSupervisorBranches([FromBody] SaveSupervisorBranchesDto req)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "BranchSupervisors", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (req == null || string.IsNullOrWhiteSpace(req.UserId))
                return Json(new { success = false, message = "يرجى اختيار المستخدم." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                if (req.AssignSupervisorRole)
                {
                    var supRole = await _roleManager.FindByNameAsync("Branch Supervisor");
                    if (supRole != null)
                    {
                        await _examService.UpdateUserRoleByIdAsync(req.UserId, supRole.Id);
                    }
                }

                var distinctBranches = (req.BranchIds ?? new List<int>()).Where(id => id > 0).Distinct().ToList();

                await conn.ExecuteAsync("DELETE FROM SupervisorBranches WHERE UserId = @UserId", new { UserId = req.UserId });

                foreach (var bId in distinctBranches)
                {
                    await conn.ExecuteAsync(
                        "INSERT INTO SupervisorBranches (UserId, BranchId) VALUES (@UserId, @BranchId)",
                        new { UserId = req.UserId, BranchId = bId });
                }

                return Json(new { success = true, message = $"تم حفظ {distinctBranches.Count} فرع بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء الحفظ: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteSupervisorBranches(string userId)
        {
            var userRoles = User.Claims.Where(c => c.Type == System.Security.Claims.ClaimTypes.Role).Select(c => c.Value).ToList();
            if (!userRoles.Contains("Admin") && !await _examService.HasSpecificPermissionAsync(userRoles, "Admin", "BranchSupervisors", "edit"))
            {
                return Json(new { success = false, message = "Permission denied." });
            }

            if (string.IsNullOrWhiteSpace(userId))
                return Json(new { success = false, message = "معرّف المستخدم غير صالح." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                int deleted = await conn.ExecuteAsync(
                    "DELETE FROM SupervisorBranches WHERE UserId = @UserId",
                    new { UserId = userId });

                return Json(new { success = true, deleted, message = "تم مسح الفروع المخصصة لهذا المستخدم بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء المسح: " + ex.Message });
            }
        }

        private async Task<List<string>> GetAllowedBranchNamesForUserAsync(ApplicationUser currentUser, SqlConnection conn)
        {
            if (currentUser == null) return new List<string>();

            var roles = User.Claims
                .Where(c => c.Type == System.Security.Claims.ClaimTypes.Role || c.Type == "role" || c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role")
                .Select(c => c.Value)
                .ToList();

            // Admin, HR, and any other global roles have full unrestricted access (null means all branches)
            bool isAdminOrHr = User.IsInRole("Admin") || User.IsInRole("HR") || User.IsInRole("Human Resources")
                               || roles.Any(r => r.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                                              || r.Equals("HR", StringComparison.OrdinalIgnoreCase)
                                              || r.Equals("Human Resources", StringComparison.OrdinalIgnoreCase));

            if (isAdminOrHr)
            {
                return null;
            }

            bool isBranchSupervisor = User.IsInRole("Branch Supervisor") || roles.Any(r => r.Equals("Branch Supervisor", StringComparison.OrdinalIgnoreCase));
            bool isBranchManager = User.IsInRole("Branch Manager") || roles.Any(r => r.Equals("Branch Manager", StringComparison.OrdinalIgnoreCase));

            // ONLY Branch Manager and Branch Supervisor are restricted by branch!
            if (!isBranchSupervisor && !isBranchManager)
            {
                return null;
            }

            var branchIds = new List<int>();

            if (isBranchSupervisor)
            {
                var supervisorBranchIds = (await conn.QueryAsync<int>(
                    "SELECT BranchId FROM SupervisorBranches WHERE UserId = @UserId", 
                    new { UserId = currentUser.Id })).ToList();
                branchIds.AddRange(supervisorBranchIds);
            }

            if (isBranchManager && currentUser.BranchId.HasValue && currentUser.BranchId.Value > 0)
            {
                branchIds.Add(currentUser.BranchId.Value);
            }

            branchIds = branchIds.Distinct().ToList();

            if (!branchIds.Any())
            {
                return new List<string>();
            }

            var names = (await conn.QueryAsync<string>(
                "SELECT BranchName FROM Branches WHERE Id IN @Ids AND BranchName IS NOT NULL AND BranchName != ''", 
                new { Ids = branchIds })).ToList();

            return names;
        }

        [HttpGet("Admin/ManageHome")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ManageHome()
        {
            var cmsData = await _homeCmsService.GetHomeCmsDataAsync(activeOnly: false);
            return View(cmsData);
        }

        [HttpPost("Admin/UploadSliderImage")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> UploadSliderImage(IFormFile file, string title, string subtitle)
        {
            if (file == null || file.Length == 0) return BadRequest(new { success = false, message = "Please select a valid image file." });
            
            bool success = await _homeCmsService.AddSliderImageAsync(file, title, subtitle);
            if (success) return Json(new { success = true, message = "Slider image uploaded successfully." });
            return BadRequest(new { success = false, message = "Failed to upload image." });
        }

        [HttpPost("Admin/DeleteSliderImage/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteSliderImage(int id)
        {
            bool success = await _homeCmsService.DeleteSliderImageAsync(id, _env.WebRootPath);
            return Json(new { success, message = success ? "Slider image deleted." : "Failed to delete slider image." });
        }

        [HttpPost("Admin/ToggleSliderImage/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ToggleSliderImage(int id)
        {
            bool success = await _homeCmsService.ToggleSliderImageAsync(id);
            return Json(new { success, message = success ? "Slider image state updated." : "Failed to update slider state." });
        }

        [HttpPost("Admin/SaveHomeSection")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SaveHomeSection(HomeSection model, IFormFile imageFile)
        {
            if (model == null) return BadRequest(new { success = false, message = "Invalid data." });
            bool success = await _homeCmsService.SaveSectionAsync(model, imageFile, _env.WebRootPath);
            return Json(new { success, message = success ? "Section saved successfully." : "Failed to save section." });
        }

        [HttpPost("Admin/DeleteHomeSection/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteHomeSection(int id)
        {
            bool success = await _homeCmsService.DeleteSectionAsync(id);
            return Json(new { success, message = success ? "Section deleted." : "Failed to delete section." });
        }

        [HttpPost("Admin/ToggleHomeSection/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ToggleHomeSection(int id)
        {
            bool success = await _homeCmsService.ToggleSectionVisibilityAsync(id);
            return Json(new { success, message = success ? "Section visibility updated." : "Failed to update section visibility." });
        }

        [HttpPost("Admin/SaveFacultyMember")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> SaveFacultyMember(HomeFacultyMember model, IFormFile imageFile)
        {
            if (model == null) return BadRequest(new { success = false, message = "Invalid data." });
            bool success = await _homeCmsService.SaveFacultyMemberAsync(model, imageFile, _env.WebRootPath);
            return Json(new { success, message = success ? "Faculty member saved successfully." : "Failed to save faculty member." });
        }

        [HttpPost("Admin/DeleteFacultyMember/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeleteFacultyMember(int id)
        {
            bool success = await _homeCmsService.DeleteFacultyMemberAsync(id, _env.WebRootPath);
            return Json(new { success, message = success ? "Faculty member deleted." : "Failed to delete faculty member." });
        }

        [HttpPost("Admin/ToggleFacultyMember/{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ToggleFacultyMember(int id)
        {
            bool success = await _homeCmsService.ToggleFacultyActiveAsync(id);
            return Json(new { success, message = success ? "Faculty status updated." : "Failed to update status." });
        }

        #region Change Requests / Dev Tickets
        [HttpGet]
        public IActionResult ChangeRequests()
        {
            ViewBag.Title = "Change Requests & Dev Tickets";
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> GetChangeRequestsList(string? status, string? priority, string? category, string? search)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var sql = @"
                    SELECT 
                        Id, TicketCode, Title, Category, Priority, Module,
                        Description, ExpectedResult, AttachmentPath, AttachmentName,
                        Status, DevNotes, CreatedByUserId, CreatedByName, CreatedByEmail,
                        CreatedAt, UpdatedAt, ResolvedAt
                    FROM ChangeRequests
                    WHERE (@Status IS NULL OR Status = @Status)
                      AND (@Priority IS NULL OR Priority = @Priority)
                      AND (@Category IS NULL OR Category = @Category)
                      AND (@Search IS NULL OR Title LIKE '%' + @Search + '%' OR TicketCode LIKE '%' + @Search + '%' OR CreatedByName LIKE '%' + @Search + '%')
                    ORDER BY CreatedAt DESC;

                    SELECT 
                        COUNT(*) as TotalCount,
                        ISNULL(SUM(CASE WHEN Status = 'Open' THEN 1 ELSE 0 END), 0) as OpenCount,
                        ISNULL(SUM(CASE WHEN Status = 'In Progress' THEN 1 ELSE 0 END), 0) as InProgressCount,
                        ISNULL(SUM(CASE WHEN Status IN ('Resolved', 'Closed') THEN 1 ELSE 0 END), 0) as ResolvedCount
                    FROM ChangeRequests;
                ";

                using var multi = await conn.QueryMultipleAsync(sql, new
                {
                    Status = string.IsNullOrWhiteSpace(status) || status.Equals("All", StringComparison.OrdinalIgnoreCase) ? null : status,
                    Priority = string.IsNullOrWhiteSpace(priority) || priority.Equals("All", StringComparison.OrdinalIgnoreCase) ? null : priority,
                    Category = string.IsNullOrWhiteSpace(category) || category.Equals("All", StringComparison.OrdinalIgnoreCase) ? null : category,
                    Search = string.IsNullOrWhiteSpace(search) ? null : search.Trim()
                });

                var tickets = (await multi.ReadAsync<Exam.DTOs.ChangeRequestDto>()).ToList();
                var summary = await multi.ReadFirstOrDefaultAsync<Exam.DTOs.ChangeRequestsSummaryDto>() ?? new Exam.DTOs.ChangeRequestsSummaryDto();

                return Json(new { success = true, tickets, summary });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetChangeRequestDetails(int id)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var ticket = await conn.QueryFirstOrDefaultAsync<Exam.DTOs.ChangeRequestDto>(
                    "SELECT * FROM ChangeRequests WHERE Id = @Id", new { Id = id });

                if (ticket == null)
                    return Json(new { success = false, message = "التذكرة غير موجودة." });

                return Json(new { success = true, ticket });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, error = ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> CreateChangeRequest([FromForm] Exam.DTOs.CreateChangeRequestDto model)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(model.Title) || string.IsNullOrWhiteSpace(model.Description))
                    return Json(new { success = false, message = "يرجى ملء عنوان وتفاصيل التذكرة." });

                var currentUser = await _userManager.GetUserAsync(User);
                string userId = currentUser?.Id ?? "Admin";
                string userName = currentUser?.FullName ?? User.Identity?.Name ?? "Administrator";
                string userEmail = currentUser?.Email ?? User.Identity?.Name ?? "admin@eltarshoubi.com";

                // Generate Unique Ticket Code
                using var conn = new SqlConnection(_connectionString);
                var nextSeq = await conn.ExecuteScalarAsync<int>(
                    "SELECT ISNULL(MAX(Id), 0) + 1 FROM ChangeRequests");
                string ticketCode = $"CR-{DateTime.Now:yyyy}-{nextSeq:D4}";

                // Handle Attachment
                string? savedRelPath = null;
                string? originalFileName = null;
                byte[]? fileBytes = null;

                if (model.Attachment != null && model.Attachment.Length > 0)
                {
                    originalFileName = Path.GetFileName(model.Attachment.FileName);
                    var ext = Path.GetExtension(originalFileName).ToLowerInvariant();
                    var allowedExts = new[] { ".jpg", ".jpeg", ".png", ".gif", ".pdf", ".docx", ".xlsx", ".zip", ".txt" };
                    if (!allowedExts.Contains(ext))
                        return Json(new { success = false, message = "نوع الملف غير مدعوم. يرجى رفع صورة أو ملف PDF/Docx." });

                    string webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                    string uploadDir = Path.Combine(webRoot, "uploads", "tickets");
                    if (!Directory.Exists(uploadDir))
                        Directory.CreateDirectory(uploadDir);

                    string uniqueFileName = $"{ticketCode}_{Guid.NewGuid():N}{ext}";
                    string fullPath = Path.Combine(uploadDir, uniqueFileName);

                    using (var fs = new FileStream(fullPath, FileMode.Create))
                    {
                        await model.Attachment.CopyToAsync(fs);
                    }

                    using (var ms = new MemoryStream())
                    {
                        model.Attachment.OpenReadStream().Position = 0;
                        await model.Attachment.CopyToAsync(ms);
                        fileBytes = ms.ToArray();
                    }

                    savedRelPath = $"/uploads/tickets/{uniqueFileName}";
                }

                // Insert into Database
                const string insertSql = @"
                    INSERT INTO ChangeRequests 
                    (TicketCode, Title, Category, Priority, Module, Description, ExpectedResult, AttachmentPath, AttachmentName, Status, CreatedByUserId, CreatedByName, CreatedByEmail, CreatedAt)
                    VALUES 
                    (@TicketCode, @Title, @Category, @Priority, @Module, @Description, @ExpectedResult, @AttachmentPath, @AttachmentName, 'Open', @CreatedByUserId, @CreatedByName, @CreatedByEmail, GETDATE());
                    SELECT CAST(SCOPE_IDENTITY() AS INT);";

                int newId = await conn.ExecuteScalarAsync<int>(insertSql, new
                {
                    TicketCode = ticketCode,
                    Title = model.Title.Trim(),
                    Category = string.IsNullOrWhiteSpace(model.Category) ? "General" : model.Category.Trim(),
                    Priority = string.IsNullOrWhiteSpace(model.Priority) ? "Medium" : model.Priority.Trim(),
                    Module = string.IsNullOrWhiteSpace(model.Module) ? "System General" : model.Module.Trim(),
                    Description = model.Description.Trim(),
                    ExpectedResult = string.IsNullOrWhiteSpace(model.ExpectedResult) ? null : model.ExpectedResult.Trim(),
                    AttachmentPath = savedRelPath,
                    AttachmentName = originalFileName,
                    CreatedByUserId = userId,
                    CreatedByName = userName,
                    CreatedByEmail = userEmail
                });

                // Build Professional HTML Email
                string priorityColor = (model.Priority ?? "").ToLower() switch
                {
                    "critical" => "#e11d48",
                    "high" => "#f59e0b",
                    "medium" => "#2563eb",
                    _ => "#64748b"
                };

                string priorityBadgeBg = (model.Priority ?? "").ToLower() switch
                {
                    "critical" => "#ffe4e6",
                    "high" => "#fef3c7",
                    "medium" => "#dbeafe",
                    _ => "#f1f5f9"
                };

                string emailSubject = $"[Eltarshoubi LMS] New Change Request #{ticketCode} - {model.Title} ({model.Priority})";
                string emailBody = $@"
<!DOCTYPE html>
<html lang='en'>
<head>
  <meta charset='utf-8'>
  <meta name='viewport' content='width=device-width, initial-scale=1.0'>
  <title>New Change Request</title>
</head>
<body style='margin:0; padding:0; background-color:#f8fafc; font-family:-apple-system,BlinkMacSystemFont,""Segoe UI"",Roboto,Helvetica,Arial,sans-serif; color:#1e293b;'>
  <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#f8fafc; padding:30px 15px;'>
    <tr>
      <td align='center'>
        <table role='presentation' width='100%' style='max-width:680px; background-color:#ffffff; border-radius:18px; overflow:hidden; box-shadow:0 10px 30px rgba(0,0,0,0.06); border:1px solid #e2e8f0;' cellspacing='0' cellpadding='0' border='0'>
          
          <!-- Header Banner -->
          <tr>
            <td style='background: linear-gradient(135deg, #0f172a 0%, #1e293b 100%); padding:32px 36px; border-bottom:3px solid #06b6d4;'>
              <table width='100%' cellspacing='0' cellpadding='0' border='0'>
                <tr>
                  <td>
                    <div style='display:inline-block; font-size:11px; font-weight:800; letter-spacing:2px; text-transform:uppercase; color:#06b6d4; margin-bottom:8px;'>
                      Eltarshoubi Academy // Dev Support Portal
                    </div>
                    <h1 style='margin:0; font-size:22px; font-weight:800; color:#ffffff; line-height:1.3;'>
                      New Change Request / Ticket
                    </h1>
                  </td>
                  <td align='right' style='vertical-align:top;'>
                    <span style='background:#06b6d4; color:#ffffff; font-weight:800; font-size:13px; padding:6px 14px; border-radius:20px; letter-spacing:1px; display:inline-block;'>
                      {ticketCode}
                    </span>
                  </td>
                </tr>
              </table>
            </td>
          </tr>

          <!-- Badges Bar -->
          <tr>
            <td style='padding:18px 36px; background-color:#f1f5f9; border-bottom:1px solid #e2e8f0;'>
              <table width='100%' cellspacing='0' cellpadding='0' border='0'>
                <tr>
                  <td>
                    <span style='display:inline-block; margin-right:8px; background:{priorityBadgeBg}; color:{priorityColor}; font-weight:800; font-size:11px; padding:4px 12px; border-radius:12px; text-transform:uppercase; border:1px solid {priorityColor}40;'>
                      Priority: {model.Priority}
                    </span>
                    <span style='display:inline-block; margin-right:8px; background:#e0e7ff; color:#4338ca; font-weight:700; font-size:11px; padding:4px 12px; border-radius:12px; text-transform:uppercase;'>
                      Category: {model.Category}
                    </span>
                    <span style='display:inline-block; background:#f3e8ff; color:#7e22ce; font-weight:700; font-size:11px; padding:4px 12px; border-radius:12px; text-transform:uppercase;'>
                      Module: {model.Module}
                    </span>
                  </td>
                  <td align='right' style='color:#64748b; font-size:12px; font-weight:600;'>
                    {DateTime.Now:dd/MM/yyyy - hh:mm tt}
                  </td>
                </tr>
              </table>
            </td>
          </tr>

          <!-- Body Content -->
          <tr>
            <td style='padding:32px 36px;'>
              
              <!-- Requester Info Card -->
              <table width='100%' cellspacing='0' cellpadding='0' border='0' style='background-color:#f8fafc; border:1px solid #e2e8f0; border-radius:12px; margin-bottom:28px;'>
                <tr>
                  <td style='padding:16px 20px;'>
                    <table width='100%' cellspacing='0' cellpadding='0' border='0'>
                      <tr>
                        <td width='50'>
                          <div style='width:40px; height:40px; background-color:#0f172a; color:#ffffff; font-size:16px; font-weight:700; border-radius:10px; text-align:center; line-height:40px;'>
                            {userName.Substring(0, 1).ToUpper()}
                          </div>
                        </td>
                        <td>
                          <div style='font-size:14px; font-weight:800; color:#0f172a;'>{userName}</div>
                          <div style='font-size:12px; color:#64748b;'>{userEmail} &bull; Admin Requester</div>
                        </td>
                      </tr>
                    </table>
                  </td>
                </tr>
              </table>

              <!-- Ticket Title -->
              <div style='margin-bottom:20px;'>
                <div style='font-size:11px; font-weight:800; text-transform:uppercase; letter-spacing:1.5px; color:#64748b; margin-bottom:6px;'>
                  Request Title / Subject
                </div>
                <div style='font-size:18px; font-weight:800; color:#0f172a; line-height:1.4;'>
                  {model.Title}
                </div>
              </div>

              <!-- Ticket Description -->
              <div style='margin-bottom:24px;'>
                <div style='font-size:11px; font-weight:800; text-transform:uppercase; letter-spacing:1.5px; color:#64748b; margin-bottom:8px;'>
                  Detailed Description
                </div>
                <div style='background-color:#f8fafc; border:1px solid #e2e8f0; border-left:4px solid #06b6d4; border-radius:8px; padding:18px 20px; font-size:14px; line-height:1.65; color:#334155; white-space:pre-wrap;'>
{model.Description}
                </div>
              </div>

              <!-- Expected Result (if provided) -->
              {(string.IsNullOrWhiteSpace(model.ExpectedResult) ? "" : $@"
              <div style='margin-bottom:24px;'>
                <div style='font-size:11px; font-weight:800; text-transform:uppercase; letter-spacing:1.5px; color:#64748b; margin-bottom:8px;'>
                  Expected Outcome / Result
                </div>
                <div style='background-color:#f0fdf4; border:1px solid #bbf7d0; border-left:4px solid #10b981; border-radius:8px; padding:16px 20px; font-size:13px; line-height:1.6; color:#166534; white-space:pre-wrap;'>
{model.ExpectedResult}
                </div>
              </div>")}

              <!-- Attachment Info -->
              {(string.IsNullOrEmpty(originalFileName) ? "" : $@"
              <div style='margin-bottom:24px; background-color:#eff6ff; border:1px dashed #93c5fd; border-radius:10px; padding:14px 18px;'>
                <table width='100%' cellspacing='0' cellpadding='0' border='0'>
                  <tr>
                    <td style='font-size:13px; font-weight:700; color:#1e40af;'>
                      📎 Attached File: {originalFileName}
                    </td>
                    <td align='right' style='font-size:12px; color:#3b82f6;'>
                      (Attached directly to this email)
                    </td>
                  </tr>
                </table>
              </div>")}

            </td>
          </tr>

          <!-- Footer -->
          <tr>
            <td style='background-color:#0f172a; padding:24px 36px; text-align:center; color:#94a3b8; font-size:11px; border-top:1px solid #1e293b;'>
              <div style='font-weight:700; color:#e2e8f0; margin-bottom:4px;'>
                Eltarshoubi Examination & LMS Management Platform
              </div>
              <div>
                This email is an automated system notification for Dev Team. Ticket ID: {ticketCode}
              </div>
            </td>
          </tr>

        </table>
      </td>
    </tr>
  </table>
</body>
</html>";

                // Dispatch Email to omaraladeeb45@gmail.com
                try
                {
                    if (fileBytes != null && fileBytes.Length > 0 && !string.IsNullOrEmpty(originalFileName))
                    {
                        await _emailSender.SendEmailWithAttachmentAsync("omaraladeeb45@gmail.com", emailSubject, emailBody, fileBytes, originalFileName);
                    }
                    else
                    {
                        await _emailSender.SendEmailAsync("omaraladeeb45@gmail.com", emailSubject, emailBody);
                    }
                }
                catch (Exception emailEx)
                {
                    System.Diagnostics.Debug.WriteLine($"[CR Email Error]: {emailEx.Message}");
                }

                return Json(new
                {
                    success = true,
                    message = "تم إنشاء التذكرة وإرسال إشعار فوري لفريق التطوير بنجاح.",
                    ticketCode = ticketCode,
                    id = newId
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateChangeRequestStatus([FromForm] Exam.DTOs.UpdateChangeRequestStatusDto model)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var isResolved = !string.IsNullOrWhiteSpace(model.Status) && 
                    (model.Status.Equals("Resolved", StringComparison.OrdinalIgnoreCase) || model.Status.Equals("Closed", StringComparison.OrdinalIgnoreCase));
                
                const string updateSql = @"
                    UPDATE ChangeRequests
                    SET Status = CASE WHEN @Status IS NOT NULL AND @Status <> '' THEN @Status ELSE Status END,
                        Priority = CASE WHEN @Priority IS NOT NULL AND @Priority <> '' THEN @Priority ELSE Priority END,
                        DevNotes = CASE WHEN @DevNotes IS NOT NULL AND @DevNotes <> '' THEN @DevNotes ELSE DevNotes END,
                        UpdatedAt = GETDATE(),
                        ResolvedAt = CASE WHEN @IsResolved = 1 THEN GETDATE() ELSE ResolvedAt END
                    WHERE Id = @Id;";

                await conn.ExecuteAsync(updateSql, new
                {
                    Id = model.Id,
                    Status = model.Status,
                    Priority = model.Priority,
                    DevNotes = model.DevNotes,
                    IsResolved = isResolved ? 1 : 0
                });

                return Json(new { success = true, message = "تم تحديث التذكرة بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateChangeRequestPriority(int id, string priority)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(priority))
                {
                    return Json(new { success = false, message = "يجب تحديد الأولوية (Priority)." });
                }

                var cleanPriority = priority.Trim();
                var validPriorities = new[] { "Critical", "High", "Medium", "Low" };
                var match = validPriorities.FirstOrDefault(p => p.Equals(cleanPriority, StringComparison.OrdinalIgnoreCase)) ?? cleanPriority;

                using var conn = new SqlConnection(_connectionString);
                const string sql = @"
                    UPDATE ChangeRequests
                    SET Priority = @Priority,
                        UpdatedAt = GETDATE()
                    WHERE Id = @Id;";

                var rows = await conn.ExecuteAsync(sql, new { Id = id, Priority = match });
                if (rows > 0)
                {
                    return Json(new { success = true, priority = match, message = $"تم تغيير الأولوية إلى {match} بنجاح." });
                }

                return Json(new { success = false, message = "التذكرة غير موجودة." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ: " + ex.Message });
            }
        }
        #endregion
    }

    internal static class BranchNameResolver
    {
        internal static int? ResolveBranchId(string excelBranch, IReadOnlyList<(int Id, string Name, string Code)> branches)
        {
            if (string.IsNullOrWhiteSpace(excelBranch) || branches == null || branches.Count == 0)
                return null;

            var raw = excelBranch.Trim();

            foreach (var (id, name, code) in branches)
            {
                if (!string.IsNullOrEmpty(code) && string.Equals(code, raw, StringComparison.OrdinalIgnoreCase))
                    return id;
            }

            foreach (var (id, name, _) in branches)
            {
                if (string.Equals(name, raw, StringComparison.OrdinalIgnoreCase))
                    return id;
            }

            var normQ = Normalize(raw);
            foreach (var (id, name, _) in branches)
            {
                if (string.IsNullOrEmpty(name)) continue;
                var normB = Normalize(name);
                if (normQ.Equals(normB, StringComparison.OrdinalIgnoreCase))
                    return id;
            }

            foreach (var (id, name, code) in branches)
            {
                if (string.IsNullOrEmpty(name)) continue;
                var normB = Normalize(name);
                if (normQ.Length < 2 || normB.Length < 2)
                    continue;
                if (normB.Contains(normQ, StringComparison.OrdinalIgnoreCase) || normQ.Contains(normB, StringComparison.OrdinalIgnoreCase))
                    return id;
            }

            if (normQ.Length >= 2)
            {
                foreach (var (id, _, code) in branches)
                {
                    if (string.IsNullOrEmpty(code) || code.Length < 2) continue;
                    if (code.Contains(raw, StringComparison.OrdinalIgnoreCase) || raw.Contains(code, StringComparison.OrdinalIgnoreCase))
                        return id;
                }
            }


            var collapsedQ = RemoveAllWhitespace(normQ);
            if (collapsedQ.Length >= 2)
            {
                foreach (var (id, name, _) in branches)
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    var collapsedB = RemoveAllWhitespace(Normalize(name));
                    if (collapsedB.Length < 2) continue;
                    if (collapsedB.Contains(collapsedQ, StringComparison.Ordinal) || collapsedQ.Contains(collapsedB, StringComparison.Ordinal))
                        return id;
                }
            }

            return null;
        }

        private static string RemoveAllWhitespace(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        }

        private static string Normalize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            s = new string(s.Select(c => c is '\u00A0' or '\u2007' or '\u202F' ? ' ' : c).ToArray());
            s = new string(s.Where(c => c is not '\u200c' and not '\u200d' and not '\ufeff' and not '\u200e' and not '\u200f').ToArray());
            try
            {
                if (s.Length > 0)
                    s = s.Normalize(NormalizationForm.FormC);
            }
            catch { /* ignore invalid sequences */ }

            var chars = s.Where(c => c < '\u064B' || c > '\u065F').ToArray();
            s = new string(chars);
            const string al = "\u0627\u0644";
            while (s.StartsWith(al, StringComparison.Ordinal))
                s = s.Substring(al.Length).TrimStart();
            return s.Trim();
        }
    }

    internal static class ShiftNameResolver
    {
        internal static int? ResolveShiftId(string rawVal, IReadOnlyList<ShiftDto> shifts)
        {
            if (string.IsNullOrWhiteSpace(rawVal) || shifts == null || shifts.Count == 0)
                return null;

            var raw = rawVal.Trim();

            // 1. Try numeric Id first
            if (int.TryParse(raw, out var numId) && shifts.Any(s => s.Id == numId))
            {
                return numId;
            }

            // Also handle double (e.g., from Excel reading cell as numeric 3.0)
            if (double.TryParse(raw, out var dblId))
            {
                int intDbl = (int)dblId;
                if (shifts.Any(s => s.Id == intDbl)) return intDbl;
            }

            // 2. Exact match on ShiftName / Identity (case-insensitive) e.g. "M12"
            var exact = shifts.FirstOrDefault(s => !string.IsNullOrEmpty(s.ShiftName) && string.Equals(s.ShiftName.Trim(), raw, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact.Id;

            // 3. Normalized match (remove spaces, dashes, underscores)
            var cleanRaw = raw.Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
            var normMatch = shifts.FirstOrDefault(s => {
                if (string.IsNullOrEmpty(s.ShiftName)) return false;
                var cleanName = s.ShiftName.Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
                return cleanName == cleanRaw;
            });
            if (normMatch != null) return normMatch.Id;

            // 4. StartsWith or Contains (e.g. "M12 (...)" or "ID: #3")
            var prefixMatch = shifts.FirstOrDefault(s => !string.IsNullOrEmpty(s.ShiftName) && (
                raw.StartsWith(s.ShiftName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                s.ShiftName.Trim().StartsWith(raw, StringComparison.OrdinalIgnoreCase)
            ));
            if (prefixMatch != null) return prefixMatch.Id;

            return null;
        }
    }

    public class BranchSupervisorViewModel
    {
        public string UserId { get; set; } = "";
        public string FullName { get; set; } = "";
        public string UserCode { get; set; } = "";
        public string Email { get; set; } = "";
        public string RoleName { get; set; } = "Branch Supervisor";
        public string MainBranchName { get; set; } = "";
        public List<int> AssignedBranchIds { get; set; } = new();
        public List<string> AssignedBranchNames { get; set; } = new();
    }

    public class SaveSupervisorBranchesDto
    {
        public string UserId { get; set; } = "";
        public List<int> BranchIds { get; set; } = new();
        public bool AssignSupervisorRole { get; set; } = false;
    }

    public class CreateAssignmentDto
    {
        public string Title { get; set; }
        public int WaveId { get; set; }
        public decimal PharmacistMaxScore { get; set; }
        public decimal AssistantMaxScore { get; set; }
        public string? TargetRoleScoresJson { get; set; }
        public DateTime ScheduledStartTime { get; set; }
        public DateTime ScheduledEndTime { get; set; }
        public List<CreateAssignmentQuestionDto> Questions { get; set; } = new();
    }

    public class UpdateAssignmentDto : CreateAssignmentDto
    {
        public int Id { get; set; }
    }

    public class CreateAssignmentQuestionDto
    {
        public int? Id { get; set; }
        public string? QuestionType { get; set; } // "CategorySelect", "ItemDefinitionMatch", or "CriteriaMatch"
        public string? TargetRole { get; set; } // "Pharmacist", "Assistant", "All"
        public decimal Points { get; set; }
        public string? CategoryName { get; set; }
        public string? GroupName { get; set; }
        public string? SubcategoryName { get; set; }
        public int? RequiredItemsCount { get; set; }
        public string? ItemDefinition { get; set; }
        public string? CorrectItemNo { get; set; }

        // Smart Criteria Match (Type 3) filters
        public string? CriteriaActiveIngredient { get; set; }
        public string? CriteriaDescription { get; set; }
        public string? CriteriaManufacturer { get; set; }
        public string? CriteriaProductForm { get; set; }
        public decimal? CriteriaPriceMin { get; set; }
        public decimal? CriteriaPriceMax { get; set; }
        public string? CriteriaPriceOp { get; set; }
        public string? CriteriaKeyFeature { get; set; }
        public string? CriteriaHowToUse { get; set; }
        public string? CustomPrompt { get; set; }
    }

    public class SyncRequest
    {
        public string Password { get; set; }
    }

    public class LocalItemDto
    {
        public string No_ { get; set; }
        public string Description { get; set; }
        public string Description2 { get; set; }
        public string ActiveIngredient { get; set; }
        public string ManufacturerName { get; set; }
        public string FormType { get; set; }
        public string ProductForm { get; set; }
        public string OriginalVendorItemNo { get; set; }
        public string HowToUse { get; set; }
        public string BlockReason { get; set; }
        public string KeyFeature { get; set; }
        public decimal? UnitPrice { get; set; }
        public string StorageInstructions { get; set; }
        public string IncentiveValue { get; set; }
        public string Color { get; set; }
        public string ItemDefinition { get; set; }
        public DateTime? DateCreated { get; set; }
        public DateTime? LastDateModified { get; set; }
        public DateTime? LastSyncedAt { get; set; }
        public bool IsCustomDefinition { get; set; }
        public string CustomDefinition { get; set; }
    }

    public class CustomDefinitionRequest
    {
        public string ItemNo { get; set; }
        public bool IsCustomDefinition { get; set; }
        public string CustomDefinition { get; set; }
    }

    public class ItemColumnFilterRule
    {
        public string? Col { get; set; }
        public string? Op { get; set; }
        public string? Val { get; set; }
    }
}

