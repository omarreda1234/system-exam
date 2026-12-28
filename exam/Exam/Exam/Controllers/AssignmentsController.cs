using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Exam.Controllers
{
    [Authorize]
    public class AssignmentsController : Controller
    {
        private readonly string _connectionString;

        public AssignmentsController(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        private static bool _assignmentSchemaV4Ensured = false;
        private async Task EnsureAssignmentFeedbackColumnsAsync(SqlConnection conn)
        {
            if (_assignmentSchemaV4Ensured) return;
            try
            {
                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerComment')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerComment NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerCommentUpdatedAt')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerCommentUpdatedAt DATETIME NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.StudentAssignmentAttempts') AND name = 'TrainerCommentBy')
                        ALTER TABLE dbo.StudentAssignmentAttempts ADD TrainerCommentBy NVARCHAR(256) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Assignments') AND name = 'Description')
                        ALTER TABLE dbo.Assignments ADD Description NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CustomPrompt')
                        ALTER TABLE dbo.AssignmentQuestions ADD CustomPrompt NVARCHAR(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssignmentQuestions') AND name = 'CriteriaDescription')
                        ALTER TABLE dbo.AssignmentQuestions ADD CriteriaDescription NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN CriteriaActiveIngredient NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN CorrectItemNo NVARCHAR(MAX) NULL;
                    ALTER TABLE dbo.AssignmentQuestions ALTER COLUMN ItemDefinition NVARCHAR(MAX) NULL;
                ");

                await conn.ExecuteAsync(@"
CREATE OR ALTER PROCEDURE dbo.sp_GradeAssignmentAttempt
    @AttemptId INT
AS
BEGIN
    SET NOCOUNT ON;
    
    DECLARE @AnswerId INT;
    DECLARE @QuestionId INT;
    DECLARE @QuestionType NVARCHAR(50);
    DECLARE @Points DECIMAL(5,2);
    DECLARE @SelectedItemNos NVARCHAR(MAX);
    
    DECLARE @CategoryName NVARCHAR(200);
    DECLARE @GroupName NVARCHAR(200);
    DECLARE @SubcategoryName NVARCHAR(200);
    DECLARE @RequiredItemsCount INT;
    
    DECLARE @CorrectItemNo NVARCHAR(MAX);

    DECLARE @CriteriaActiveIngredient NVARCHAR(MAX);
    DECLARE @CriteriaDescription NVARCHAR(MAX);
    DECLARE @CriteriaManufacturer NVARCHAR(MAX);
    DECLARE @CriteriaProductForm NVARCHAR(MAX);
    DECLARE @CriteriaPriceMin DECIMAL(18,2);
    DECLARE @CriteriaPriceMax DECIMAL(18,2);
    DECLARE @CriteriaPriceOp NVARCHAR(10);
    DECLARE @CriteriaKeyFeature NVARCHAR(MAX);
    DECLARE @CriteriaHowToUse NVARCHAR(MAX);
    
    DECLARE @IsCorrect BIT;
    DECLARE @EarnedPoints DECIMAL(5,2);
    
    DECLARE AnswerCursor CURSOR FOR 
    SELECT 
        a.Id, a.QuestionId, q.QuestionType, q.Points, a.SelectedItemNos,
        q.CategoryName, q.GroupName, q.SubcategoryName, q.RequiredItemsCount, q.CorrectItemNo,
        q.CriteriaActiveIngredient, q.CriteriaDescription, q.CriteriaManufacturer, q.CriteriaProductForm,
        q.CriteriaPriceMin, q.CriteriaPriceMax, q.CriteriaPriceOp, q.CriteriaKeyFeature, q.CriteriaHowToUse
    FROM dbo.StudentAssignmentAnswers a
    INNER JOIN dbo.AssignmentQuestions q ON a.QuestionId = q.Id
    WHERE a.AttemptId = @AttemptId;
    
    OPEN AnswerCursor;
    FETCH NEXT FROM AnswerCursor INTO 
        @AnswerId, @QuestionId, @QuestionType, @Points, @SelectedItemNos,
        @CategoryName, @GroupName, @SubcategoryName, @RequiredItemsCount, @CorrectItemNo,
        @CriteriaActiveIngredient, @CriteriaDescription, @CriteriaManufacturer, @CriteriaProductForm,
        @CriteriaPriceMin, @CriteriaPriceMax, @CriteriaPriceOp, @CriteriaKeyFeature, @CriteriaHowToUse;
        
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @IsCorrect = 0;
        SET @EarnedPoints = 0.00;
        
        IF @QuestionType = 'CategorySelect'
        BEGIN
            DECLARE @MatchedCount INT = 0;
            SELECT @MatchedCount = COUNT(DISTINCT i.No_)
            FROM STRING_SPLIT(@SelectedItemNos, ',') s
            INNER JOIN dbo.Items i ON LTRIM(RTRIM(s.value)) = i.No_
            WHERE i.[Storage Instructions] = @CategoryName
              AND i.[Incentive value] = @GroupName
              AND i.Color = @SubcategoryName;
              
            IF @RequiredItemsCount > 0
            BEGIN
                IF @MatchedCount >= @RequiredItemsCount
                BEGIN
                    SET @IsCorrect = 1;
                    SET @EarnedPoints = @Points;
                END
                ELSE
                BEGIN
                    SET @EarnedPoints = CAST(@MatchedCount AS DECIMAL(5,2)) / CAST(@RequiredItemsCount AS DECIMAL(5,2)) * @Points;
                    IF @MatchedCount > 0 SET @IsCorrect = 1;
                END
            END
        END
        ELSE IF @QuestionType = 'ItemDefinitionMatch'
        BEGIN
            IF LTRIM(RTRIM(@SelectedItemNos)) = LTRIM(RTRIM(@CorrectItemNo))
            BEGIN
                SET @IsCorrect = 1;
                SET @EarnedPoints = @Points;
            END
        END
        ELSE IF @QuestionType = 'CriteriaMatch'
        BEGIN
            DECLARE @CriteriaMatchedCount INT = 0;
            SELECT @CriteriaMatchedCount = COUNT(DISTINCT i.No_)
            FROM STRING_SPLIT(@SelectedItemNos, ',') s
            INNER JOIN dbo.Items i ON LTRIM(RTRIM(s.value)) = i.No_
            WHERE 
                (
                    @CriteriaActiveIngredient IS NULL
                    OR LTRIM(RTRIM(@CriteriaActiveIngredient)) = ''
                    OR EXISTS (
                        SELECT 1
                        FROM STRING_SPLIT(REPLACE(@CriteriaActiveIngredient, '||', NCHAR(31)), NCHAR(31)) ing
                        WHERE LTRIM(RTRIM(ing.value)) <> ''
                          AND i.[Active Ingredient] LIKE '%' + LTRIM(RTRIM(ing.value)) + '%'
                    )
                )
                AND (
                    @CriteriaDescription IS NULL
                    OR LTRIM(RTRIM(@CriteriaDescription)) = ''
                    OR EXISTS (
                        SELECT 1
                        FROM STRING_SPLIT(REPLACE(@CriteriaDescription, '||', NCHAR(31)), NCHAR(31)) kw
                        WHERE LTRIM(RTRIM(kw.value)) <> ''
                          AND (
                              i.[Description] LIKE '%' + LTRIM(RTRIM(kw.value)) + '%'
                              OR i.[Description 2] LIKE '%' + LTRIM(RTRIM(kw.value)) + '%'
                          )
                    )
                )
                AND (
                    @CriteriaManufacturer IS NULL
                    OR LTRIM(RTRIM(@CriteriaManufacturer)) = ''
                    OR EXISTS (
                        SELECT 1
                        FROM STRING_SPLIT(REPLACE(@CriteriaManufacturer, '||', NCHAR(31)), NCHAR(31)) mfr
                        WHERE LTRIM(RTRIM(mfr.value)) <> ''
                          AND i.[Manufacturer Name] LIKE '%' + LTRIM(RTRIM(mfr.value)) + '%'
                    )
                )
                AND (
                    @CriteriaProductForm IS NULL
                    OR LTRIM(RTRIM(@CriteriaProductForm)) = ''
                    OR EXISTS (
                        SELECT 1
                        FROM STRING_SPLIT(REPLACE(@CriteriaProductForm, '||', NCHAR(31)), NCHAR(31)) pf
                        WHERE LTRIM(RTRIM(pf.value)) <> ''
                          AND i.[Form Type] LIKE '%' + LTRIM(RTRIM(pf.value)) + '%'
                    )
                )
                AND (@CriteriaHowToUse IS NULL OR @CriteriaHowToUse = '' OR i.[Original Vendor Item No_] LIKE '%' + @CriteriaHowToUse + '%')
                AND (@CriteriaKeyFeature IS NULL OR @CriteriaKeyFeature = '' OR i.[Block Reason] LIKE '%' + @CriteriaKeyFeature + '%')
                AND (
                    @CriteriaPriceMin IS NULL 
                    OR (@CriteriaPriceOp = '>=' AND ISNULL(i.[Unit Price], 0) >= @CriteriaPriceMin)
                    OR (@CriteriaPriceOp = '<=' AND ISNULL(i.[Unit Price], 0) <= @CriteriaPriceMin)
                    OR (@CriteriaPriceOp = '=' AND ISNULL(i.[Unit Price], 0) = @CriteriaPriceMin)
                    OR (@CriteriaPriceOp = '>' AND ISNULL(i.[Unit Price], 0) > @CriteriaPriceMin)
                    OR (@CriteriaPriceOp = '<' AND ISNULL(i.[Unit Price], 0) < @CriteriaPriceMin)
                    OR (@CriteriaPriceOp = 'BETWEEN' AND ISNULL(i.[Unit Price], 0) >= @CriteriaPriceMin AND (@CriteriaPriceMax IS NULL OR ISNULL(i.[Unit Price], 0) <= @CriteriaPriceMax))
                );

            IF @RequiredItemsCount > 0
            BEGIN
                IF @CriteriaMatchedCount >= @RequiredItemsCount
                BEGIN
                    SET @IsCorrect = 1;
                    SET @EarnedPoints = @Points;
                END
                ELSE
                BEGIN
                    SET @EarnedPoints = CAST(@CriteriaMatchedCount AS DECIMAL(5,2)) / CAST(@RequiredItemsCount AS DECIMAL(5,2)) * @Points;
                    IF @CriteriaMatchedCount > 0 SET @IsCorrect = 1;
                END
            END
        END
        ELSE IF @QuestionType = 'SpecificItems'
        BEGIN
            DECLARE @SpecificMatchedCount INT = 0;
            DECLARE @EffectiveReqCount INT = CASE WHEN ISNULL(@RequiredItemsCount, 0) > 0 THEN @RequiredItemsCount ELSE 1 END;

            ;WITH StudentPicks AS (
                SELECT DISTINCT TOP (@EffectiveReqCount) LTRIM(RTRIM(value)) AS ItemNo
                FROM STRING_SPLIT(ISNULL(@SelectedItemNos, ''), ',')
                WHERE LTRIM(RTRIM(value)) <> ''
            ),
            AllowedItems AS (
                SELECT DISTINCT LTRIM(RTRIM(value)) AS ItemNo
                FROM STRING_SPLIT(ISNULL(@CorrectItemNo, ''), ',')
                WHERE LTRIM(RTRIM(value)) <> ''
            )
            SELECT @SpecificMatchedCount = COUNT(1)
            FROM StudentPicks sp
            INNER JOIN AllowedItems ai ON sp.ItemNo = ai.ItemNo;

            IF @SpecificMatchedCount >= @EffectiveReqCount
            BEGIN
                SET @IsCorrect = 1;
                SET @EarnedPoints = @Points;
            END
            ELSE IF @SpecificMatchedCount > 0
            BEGIN
                SET @IsCorrect = 0;
                SET @EarnedPoints = CAST(@SpecificMatchedCount AS DECIMAL(5,2)) / CAST(@EffectiveReqCount AS DECIMAL(5,2)) * @Points;
            END
        END
        
        UPDATE dbo.StudentAssignmentAnswers
        SET IsCorrect = @IsCorrect, EarnedPoints = @EarnedPoints
        WHERE Id = @AnswerId;
        
        FETCH NEXT FROM AnswerCursor INTO 
            @AnswerId, @QuestionId, @QuestionType, @Points, @SelectedItemNos,
            @CategoryName, @GroupName, @SubcategoryName, @RequiredItemsCount, @CorrectItemNo,
            @CriteriaActiveIngredient, @CriteriaDescription, @CriteriaManufacturer, @CriteriaProductForm,
            @CriteriaPriceMin, @CriteriaPriceMax, @CriteriaPriceOp, @CriteriaKeyFeature, @CriteriaHowToUse;
    END;
    
    CLOSE AnswerCursor;
    DEALLOCATE AnswerCursor;
    
    DECLARE @TotalScore DECIMAL(5,2);
    SELECT @TotalScore = SUM(EarnedPoints) FROM dbo.StudentAssignmentAnswers WHERE AttemptId = @AttemptId;
    
    UPDATE dbo.StudentAssignmentAttempts
    SET Score = ISNULL(@TotalScore, 0.00),
        EndTime = ISNULL(EndTime, GETDATE()),
        Status = 'Completed'
    WHERE Id = @AttemptId;
END;");
                _assignmentSchemaV4Ensured = true;
            }
            catch { }
        }

        private string GetStudentRole()
        {
            var roleClaim = User.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role)?.Value ?? "All";
            var r = roleClaim.ToLower();
            if (r.Contains("pharmacist") || r.Contains("صيدل") || r.Contains("doctor")) return "Pharmacist";
            if (r.Contains("assistant") || r.Contains("مساعد")) return "Assistant";
            return "All";
        }

        [HttpGet("Assignments")]
        public async Task<IActionResult> Index()
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId)) return Challenge();

            var studentRole = GetStudentRole();

            using var conn = new SqlConnection(_connectionString);
            await EnsureAssignmentFeedbackColumnsAsync(conn);
            await AutoFinalizeExpiredAttemptsAsync(conn, userId: userId);
            
            // Get all approved active waves for student
            var waves = (await conn.QueryAsync<dynamic>(@"
                SELECT uw.WaveId, w.WaveName 
                FROM dbo.UserWaves uw WITH (NOLOCK)
                INNER JOIN dbo.TrainingWaves w WITH (NOLOCK) ON uw.WaveId = w.Id
                WHERE uw.UserId = @UserId
                  AND ISNULL(uw.IsDeactivated, 0) = 0
                  AND ISNULL(uw.IsActive, 1) = 1
                  AND ISNULL(uw.ApprovalStatus, 'Approved') = 'Approved'", 
                new { UserId = userId })).ToList();

            var waveIds = waves.Select(w => (int)w.WaveId).Distinct().ToList();

            if (!waveIds.Any())
            {
                var hasAnyAttempts = await conn.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(1) FROM dbo.StudentAssignmentAttempts WHERE UserId = @UserId", new { UserId = userId });
                if (hasAnyAttempts == 0)
                {
                    ViewBag.NoWave = true;
                    return View(new List<dynamic>());
                }
            }

            ViewBag.NoWave = false;
            var waveNames = waves.Select(w => (string)w.WaveName).Distinct().ToList();
            ViewBag.WaveName = waveNames.Any() ? (waveNames.Count == 1 ? waveNames.First() : string.Join(" | ", waveNames)) : "All Batches";
            ViewBag.StudentRole = studentRole;

            // Ensure TargetRoleScoresJson column exists
            await conn.ExecuteAsync(@"
                IF COL_LENGTH('dbo.Assignments', 'TargetRoleScoresJson') IS NULL
                    ALTER TABLE dbo.Assignments ADD TargetRoleScoresJson NVARCHAR(MAX) NULL;");

            var userRolesList = User.Claims
                .Where(c => c.Type == ClaimTypes.Role)
                .Select(c => c.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToList();
            bool isAdminUser = userRolesList.Any(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase));

            // List assignments for student across all enrolled waves, plus any with existing attempts
            var rawList = (await conn.QueryAsync<dynamic>(@"
                WITH RankedAttempts AS (
                    SELECT Id, AssignmentId, UserId, Status, Score, 
                           TrainerComment, TrainerCommentUpdatedAt, TrainerCommentBy,
                           ROW_NUMBER() OVER (PARTITION BY AssignmentId, UserId ORDER BY CASE WHEN Status = 'Completed' THEN 1 WHEN Status = 'InProgress' THEN 2 ELSE 3 END, Id DESC) as rn
                    FROM dbo.StudentAssignmentAttempts WITH (NOLOCK)
                    WHERE UserId = @UserId
                )
                SELECT a.Id, a.Title, ISNULL(a.Description, N'') AS Description, a.ScheduledStartTime, a.ScheduledEndTime, a.CreatedAt,
                       a.PharmacistMaxScore, a.AssistantMaxScore, a.TargetRoleScoresJson, a.WaveId,
                       ISNULL(w.WaveName, N'غير محدد') AS WaveName,
                       att.Status AS AttemptStatus, att.Score AS AttemptScore, att.Id AS AttemptId,
                       ISNULL(att.TrainerComment, N'') AS TrainerComment,
                       att.TrainerCommentUpdatedAt,
                       ISNULL(att.TrainerCommentBy, N'') AS TrainerCommentBy
                FROM dbo.Assignments a
                LEFT JOIN dbo.TrainingWaves w ON a.WaveId = w.Id
                LEFT JOIN RankedAttempts att ON a.Id = att.AssignmentId AND att.rn = 1
                WHERE (a.WaveId IN @WaveIds OR a.Id IN (SELECT AssignmentId FROM dbo.StudentAssignmentAttempts WHERE UserId = @UserId))
                ORDER BY a.ScheduledStartTime DESC, a.Id DESC",
                new { WaveIds = waveIds.Any() ? waveIds : new List<int> { -1 }, UserId = userId })).ToList();

            var list = rawList.Where(a =>
            {
                if (isAdminUser || a.AttemptId != null) return true;
                string? json = a.TargetRoleScoresJson as string;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try
                    {
                        var map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, decimal>>(json);
                        if (map != null && map.Count > 0)
                        {
                            return map.Any(kv => kv.Value > 0 && userRolesList.Any(ur => string.Equals(ur, kv.Key, StringComparison.OrdinalIgnoreCase)));
                        }
                    }
                    catch { }
                }
                if (studentRole == "All") return true;
                if (studentRole == "Pharmacist") return Convert.ToDecimal(a.PharmacistMaxScore ?? 0) > 0;
                if (studentRole == "Assistant") return Convert.ToDecimal(a.AssistantMaxScore ?? 0) > 0;
                return true;
            }).ToList();

            return View(list);
        }

        [HttpGet("go/{token}")]
        public async Task<IActionResult> TimedAccessEntry(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                ViewBag.Reason = "الرابط غير صالح.";
                return View("~/Views/Home/LinkExpired.cshtml");
            }

            using var conn = new SqlConnection(_connectionString);
            var link = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                IF OBJECT_ID('dbo.TimedAccessLinks', 'U') IS NOT NULL
                BEGIN
                    SELECT TOP 1 Id, Token, TargetType, TargetId, Title, ExpiresAt, IsRevoked
                    FROM dbo.TimedAccessLinks WITH (NOLOCK)
                    WHERE Token = @Token
                END", new { Token = token.Trim() });

            if (link == null)
            {
                ViewBag.Reason = "هذا الرابط غير موجود أو غير صالح.";
                return View("~/Views/Home/LinkExpired.cshtml");
            }

            DateTime expiresAt = (DateTime)link.ExpiresAt;
            bool isRevoked = link.IsRevoked != null && (bool)link.IsRevoked;

            if (isRevoked || DateTime.Now > expiresAt)
            {
                ViewBag.Reason = isRevoked
                    ? "تم إلغاء هذا الرابط من قبل الإدارة."
                    : "انتهت صلاحية هذا الرابط ولا يمكن استخدامه بعد الموعد المحدد.";
                ViewBag.ExpiresAtText = expiresAt.ToString("yyyy-MM-dd HH:mm");
                return View("~/Views/Home/LinkExpired.cshtml");
            }

            string targetType = ((string)(link.TargetType ?? "")).Trim();
            int targetId = (int)link.TargetId;

            if (string.Equals(targetType, "Quiz", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetType, "Exam", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToAction("Start", "Exams", new { id = targetId, accessToken = token.Trim() });
            }

            return RedirectToAction("Take", "Assignments", new { id = targetId, accessToken = token.Trim() });
        }

        [HttpGet("Assignments/Take/{id}")]
        public async Task<IActionResult> Take(int id, string? accessToken = null)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId)) return Challenge();

            using var conn = new SqlConnection(_connectionString);
            await EnsureAssignmentFeedbackColumnsAsync(conn);

            var assignment = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT * FROM dbo.Assignments WHERE Id = @Id",
                new { Id = id });

            if (assignment == null) return NotFound();

            if (!User.IsInRole("Admin"))
            {
                var isApprovedInWave = await conn.ExecuteScalarAsync<int>(@"
                    SELECT COUNT(1)
                    FROM dbo.UserWaves WITH (NOLOCK)
                    WHERE UserId = @UserId
                      AND WaveId = @WaveId
                      AND ISNULL(IsDeactivated, 0) = 0
                      AND ISNULL(IsActive, 1) = 1
                      AND ISNULL(ApprovalStatus, 'Approved') = 'Approved'",
                    new { UserId = userId, WaveId = (int)assignment.WaveId });

                if (isApprovedInWave == 0)
                {
                    TempData["ErrorMessage"] = "طلب انضمامك لهذه الدفعة قيد المراجعة (Pending) أو غير معتمد بعد.";
                    return RedirectToAction("Profile", "Home");
                }
            }

            DateTime? validLinkExpiresAt = null;
            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                validLinkExpiresAt = await conn.QueryFirstOrDefaultAsync<DateTime?>(@"
                    IF OBJECT_ID('dbo.TimedAccessLinks', 'U') IS NOT NULL
                    BEGIN
                        SELECT TOP 1 ExpiresAt
                        FROM dbo.TimedAccessLinks WITH (NOLOCK)
                        WHERE Token = @Token
                          AND TargetType = 'Assignment'
                          AND TargetId = @TargetId
                          AND ISNULL(IsRevoked, 0) = 0
                          AND ExpiresAt >= GETDATE()
                    END", new { Token = accessToken.Trim(), TargetId = id });
            }

            var now = DateTime.Now;
            if (!validLinkExpiresAt.HasValue && (now < (DateTime)assignment.ScheduledStartTime || now > (DateTime)assignment.ScheduledEndTime))
            {
                TempData["ErrorMessage"] = "Sorry, this assignment is currently unavailable.";
                return RedirectToAction("Index");
            }

            var studentRole = GetStudentRole();

            // Find or create attempt
            var attempt = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT * FROM dbo.StudentAssignmentAttempts 
                WHERE AssignmentId = @AssignmentId AND UserId = @UserId",
                new { AssignmentId = id, UserId = userId });

            int attemptId;
            if (attempt != null)
            {
                if ((string)attempt.Status == "Completed")
                {
                    return RedirectToAction("Result", new { id = (int)attempt.Id });
                }
                attemptId = (int)attempt.Id;
            }
            else
            {
                attemptId = await conn.QuerySingleAsync<int>(@"
                    INSERT INTO dbo.StudentAssignmentAttempts (AssignmentId, UserId, StartTime, Score, Status)
                    OUTPUT INSERTED.Id
                    VALUES (@AssignmentId, @UserId, GETDATE(), 0.00, 'InProgress')",
                    new { AssignmentId = id, UserId = userId });
            }

            var userRolesForQ = User.Claims
                .Where(c => c.Type == ClaimTypes.Role)
                .Select(c => c.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToList();
            if (!string.IsNullOrWhiteSpace(studentRole) && !userRolesForQ.Contains(studentRole))
                userRolesForQ.Add(studentRole);

            // Get questions for assignment matching student's role(s) or 'All'
            var questions = (await conn.QueryAsync<dynamic>(@"
                SELECT Id, QuestionType, Points, CategoryName, GroupName, SubcategoryName, RequiredItemsCount, ItemDefinition,
                       CriteriaActiveIngredient, CriteriaDescription, CriteriaManufacturer, CriteriaProductForm, 
                       CriteriaPriceMin, CriteriaPriceMax, CriteriaPriceOp, CriteriaKeyFeature, CriteriaHowToUse,
                       ISNULL(CustomPrompt, N'') AS CustomPrompt
                FROM dbo.AssignmentQuestions
                WHERE AssignmentId = @AssignmentId AND (TargetRole = 'All' OR TargetRole IN @UserRoles)",
                new { AssignmentId = id, UserRoles = userRolesForQ })).ToList();

            // Get any already saved answers for this attempt
            var savedAnswers = (await conn.QueryAsync<dynamic>(@"
                SELECT QuestionId, SelectedItemNos FROM dbo.StudentAssignmentAnswers WHERE AttemptId = @AttemptId",
                new { AttemptId = attemptId })).ToDictionary(
                    x => (int)x.QuestionId,
                    x => (string)x.SelectedItemNos
                );

            var savedItemMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var savedCodes = savedAnswers.Values
                .SelectMany(v => (v ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (savedCodes.Any())
            {
                var itemsInfo = await conn.QueryAsync<dynamic>(@"
                    SELECT No_, ISNULL([Description], N'') AS Description, ISNULL([Manufacturer Name], N'') AS Manufacturer, [Unit Price] AS UnitPrice
                    FROM dbo.Items WITH (NOLOCK)
                    WHERE No_ IN @Codes", new { Codes = savedCodes });

                foreach (var it in itemsInfo)
                {
                    string code = ((string)(it.No_ ?? "")).Trim();
                    string desc = ((string)(it.Description ?? "")).Trim();
                    string mfr = ((string)(it.Manufacturer ?? "")).Trim();
                    decimal? price = it.UnitPrice as decimal?;
                    if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(desc))
                    {
                        string extra = "";
                        if (!string.IsNullOrEmpty(mfr)) extra += $" ({mfr}";
                        if (price.HasValue && price.Value > 0) extra += string.IsNullOrEmpty(extra) ? $" ({price.Value:0.##} EGP)" : $" | {price.Value:0.##} EGP)";
                        else if (!string.IsNullOrEmpty(extra)) extra += ")";
                        savedItemMap[code] = desc + extra;
                    }
                }
            }

            ViewBag.Assignment = assignment;
            ViewBag.AttemptId = attemptId;
            ViewBag.StudentRole = studentRole;
            ViewBag.SavedAnswers = savedAnswers;
            ViewBag.SavedItemMap = savedItemMap;

            return View(questions);
        }

        private static async Task AutoFinalizeExpiredAttemptsAsync(SqlConnection conn, string? userId = null, int? assignmentId = null)
        {
            try
            {
                var expiredIds = (await conn.QueryAsync<int>(@"
                    SELECT sa.Id
                    FROM dbo.StudentAssignmentAttempts sa WITH (NOLOCK)
                    INNER JOIN dbo.Assignments a WITH (NOLOCK) ON sa.AssignmentId = a.Id
                    WHERE sa.Status = 'InProgress'
                      AND a.ScheduledEndTime < GETDATE()
                      AND (@UserId IS NULL OR sa.UserId = @UserId)
                      AND (@AssignmentId IS NULL OR sa.AssignmentId = @AssignmentId)",
                    new { UserId = userId, AssignmentId = assignmentId })).ToList();

                foreach (var attId in expiredIds)
                {
                    await conn.ExecuteAsync("dbo.sp_GradeAssignmentAttempt", new { AttemptId = attId }, commandType: CommandType.StoredProcedure);
                }
            }
            catch { }
        }

        private static async Task<string?> FindDuplicateProductAcrossTraineesAsync(
            SqlConnection conn,
            int attemptId,
            int questionId,
            IEnumerable<string> itemCodes)
        {
            var codes = itemCodes
                .Select(c => (c ?? "").Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!codes.Any()) return null;

            var qType = await conn.QueryFirstOrDefaultAsync<string>(
                "SELECT QuestionType FROM dbo.AssignmentQuestions WITH (NOLOCK) WHERE Id = @QuestionId",
                new { QuestionId = questionId });

            if (!string.Equals(qType, "CategorySelect", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(qType, "CriteriaMatch", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var otherSelectedRaw = (await conn.QueryAsync<string>(@"
                SELECT ans.SelectedItemNos
                FROM dbo.StudentAssignmentAnswers ans WITH (NOLOCK)
                INNER JOIN dbo.StudentAssignmentAttempts att WITH (NOLOCK) ON ans.AttemptId = att.Id
                WHERE ans.QuestionId = @QuestionId
                  AND ans.AttemptId <> @AttemptId
                  AND att.UserId <> (SELECT UserId FROM dbo.StudentAssignmentAttempts WITH (NOLOCK) WHERE Id = @AttemptId)
                  AND ans.SelectedItemNos IS NOT NULL
                  AND LTRIM(RTRIM(ans.SelectedItemNos)) <> ''",
                new { QuestionId = questionId, AttemptId = attemptId })).ToList();

            var usedByOthers = new HashSet<string>(
                otherSelectedRaw.SelectMany(r => r.Split(',', StringSplitOptions.RemoveEmptyEntries)).Select(x => x.Trim()),
                StringComparer.OrdinalIgnoreCase);

            return codes.FirstOrDefault(c => usedByOthers.Contains(c));
        }

        [HttpGet("Assignments/CheckProductAlreadyUsed")]
        public async Task<IActionResult> CheckProductAlreadyUsed(int questionId, int attemptId, string itemCode)
        {
            if (questionId <= 0 || attemptId <= 0 || string.IsNullOrWhiteSpace(itemCode))
                return Json(new { alreadyUsed = false });

            using var conn = new SqlConnection(_connectionString);
            var dup = await FindDuplicateProductAcrossTraineesAsync(conn, attemptId, questionId, new[] { itemCode });
            if (!string.IsNullOrEmpty(dup))
            {
                return Json(new
                {
                    alreadyUsed = true,
                    message = $"الصنف ({dup}) سبق اختياره من زميل آخر في هذا السؤال (سواء في نفس الفرع أو فرع آخر). يرجى اختيار صنف آخر."
                });
            }
            return Json(new { alreadyUsed = false });
        }

        [HttpPost("Assignments/SaveDraft")]
        public async Task<IActionResult> SaveDraft([FromBody] SubmitAssignmentDto model)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId) || model == null || model.AttemptId <= 0)
                return Json(new { success = false });

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            var attempt = await conn.QueryFirstOrDefaultAsync<dynamic>(
                "SELECT Id, Status FROM dbo.StudentAssignmentAttempts WHERE Id = @Id AND UserId = @UserId",
                new { Id = model.AttemptId, UserId = userId });

            if (attempt == null || (string)attempt.Status == "Completed")
                return Json(new { success = false });

            if (model.Answers != null && model.Answers.Any())
            {
                foreach (var ans in model.Answers)
                {
                    var picked = (ans.SelectedItemNos ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                    var dup = await FindDuplicateProductAcrossTraineesAsync(conn, model.AttemptId, ans.QuestionId, picked);
                    if (!string.IsNullOrEmpty(dup))
                    {
                        return Json(new
                        {
                            success = false,
                            duplicateCode = dup,
                            questionId = ans.QuestionId,
                            message = $"الصنف ({dup}) سبق اختياره من زميل آخر في هذا السؤال (سواء في نفس الفرع أو فرع آخر). يرجى اختيار صنف آخر."
                        });
                    }
                }
            }

            using var transaction = conn.BeginTransaction();
            try
            {
                await conn.ExecuteAsync("DELETE FROM dbo.StudentAssignmentAnswers WHERE AttemptId = @AttemptId",
                    new { AttemptId = model.AttemptId }, transaction: transaction);

                if (model.Answers != null && model.Answers.Any())
                {
                    const string insertSql = @"
                        INSERT INTO dbo.StudentAssignmentAnswers (AttemptId, QuestionId, SelectedItemNos, IsCorrect, EarnedPoints)
                        VALUES (@AttemptId, @QuestionId, @SelectedItemNos, 0, 0.00)";
                    foreach (var ans in model.Answers)
                    {
                        await conn.ExecuteAsync(insertSql, new
                        {
                            AttemptId = model.AttemptId,
                            ans.QuestionId,
                            SelectedItemNos = ans.SelectedItemNos ?? ""
                        }, transaction: transaction);
                    }
                }

                transaction.Commit();
                return Json(new { success = true });
            }
            catch
            {
                transaction.Rollback();
                return Json(new { success = false });
            }
        }

        [HttpPost("Assignments/Submit")]
        public async Task<IActionResult> Submit([FromBody] SubmitAssignmentDto model)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId)) return Challenge();

            if (model == null || model.AttemptId <= 0)
            {
                return Json(new { success = false, message = "Invalid submission details." });
            }

            using var conn = new SqlConnection(_connectionString);
            await EnsureAssignmentFeedbackColumnsAsync(conn);
            await conn.OpenAsync();

            // Check if attempt exists and belongs to user
            var attempt = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT * FROM dbo.StudentAssignmentAttempts WHERE Id = @Id AND UserId = @UserId",
                new { Id = model.AttemptId, UserId = userId });

            if (attempt == null)
            {
                return Json(new { success = false, message = "Attempt not found." });
            }

            if ((string)attempt.Status == "Completed")
            {
                return Json(new { success = true, message = "Assignment already submitted." });
            }

            if (model.Answers != null && model.Answers.Any())
            {
                foreach (var ans in model.Answers)
                {
                    var picked = (ans.SelectedItemNos ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                    var dup = await FindDuplicateProductAcrossTraineesAsync(conn, model.AttemptId, ans.QuestionId, picked);
                    if (!string.IsNullOrEmpty(dup))
                    {
                        return Json(new
                        {
                            success = false,
                            message = $"الصنف ({dup}) سبق اختياره من زميل آخر في هذا السؤال (سواء في نفس الفرع أو فرع آخر). يرجى حذفه واختيار صنف آخر قبل التسليم."
                        });
                    }
                }
            }

            using var transaction = conn.BeginTransaction();
            try
            {
                // Delete previous answers for this attempt just in case
                await conn.ExecuteAsync("DELETE FROM dbo.StudentAssignmentAnswers WHERE AttemptId = @AttemptId", 
                    new { AttemptId = model.AttemptId }, transaction: transaction);

                // Insert new answers
                if (model.Answers != null && model.Answers.Any())
                {
                    string insertSql = @"
                        INSERT INTO dbo.StudentAssignmentAnswers (AttemptId, QuestionId, SelectedItemNos, IsCorrect, EarnedPoints)
                        VALUES (@AttemptId, @QuestionId, @SelectedItemNos, 0, 0.00)";

                    foreach (var ans in model.Answers)
                    {
                        await conn.ExecuteAsync(insertSql, new
                        {
                            AttemptId = model.AttemptId,
                            ans.QuestionId,
                            SelectedItemNos = ans.SelectedItemNos ?? ""
                        }, transaction: transaction);
                    }
                }

                transaction.Commit();

                // Grade using stored procedure
                await conn.ExecuteAsync("dbo.sp_GradeAssignmentAttempt", 
                    new { AttemptId = model.AttemptId }, 
                    commandType: CommandType.StoredProcedure);

                return Json(new { success = true, message = "Assignment submitted and graded successfully!" });
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                return Json(new { success = false, message = "Error submitting: " + ex.Message });
            }
        }

        [HttpGet("Assignments/Result/{id}")]
        public async Task<IActionResult> Result(int id)
        {
            var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (string.IsNullOrEmpty(userId)) return Challenge();

            // Check if user is staff/admin
            var isAdmin = User.IsInRole("Admin") || 
                          User.IsInRole("HR") || 
                          User.IsInRole("Human Resources") || 
                          User.IsInRole("Branch Manager") || 
                          User.IsInRole("Branch Supervisor") || 
                          User.IsInRole("SoftSkills Specialist");

            using var conn = new SqlConnection(_connectionString);
            await EnsureAssignmentFeedbackColumnsAsync(conn);

            var attempt = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT att.*, a.Title, a.PharmacistMaxScore, a.AssistantMaxScore, u.FullName AS StudentName
                FROM dbo.StudentAssignmentAttempts att
                INNER JOIN dbo.Assignments a ON att.AssignmentId = a.Id
                INNER JOIN dbo.AspNetUsers u ON att.UserId = u.Id
                WHERE att.Id = @Id",
                new { Id = id });

            if (attempt == null) return NotFound();

            // Allow the trainee who completed this assignment OR Admin/Supervisor
            if (!isAdmin && (string)attempt.UserId != userId)
            {
                return Forbid();
            }

            // Find the student's role in the database rather than using the current Admin's identity claims
            string studentRole = "All";
            var roleName = await conn.QueryFirstOrDefaultAsync<string>(@"
                SELECT r.Name 
                FROM dbo.AspNetRoles r
                INNER JOIN dbo.AspNetUserRoles ur ON r.Id = ur.RoleId
                WHERE ur.UserId = @UserId", 
                new { UserId = (string)attempt.UserId });

            if (!string.IsNullOrEmpty(roleName))
            {
                var r = roleName.ToLower();
                if (r.Contains("pharmacist") || r.Contains("صيدل") || r.Contains("doctor")) studentRole = "Pharmacist";
                else if (r.Contains("assistant") || r.Contains("مساعد")) studentRole = "Assistant";
            }

            // Fetch questions and student answers
            var details = (await conn.QueryAsync<dynamic>(@"
                SELECT q.Id AS QuestionId, q.QuestionType, q.Points, q.CategoryName, q.GroupName, q.SubcategoryName, q.RequiredItemsCount, q.ItemDefinition, q.CorrectItemNo,
                       q.CriteriaActiveIngredient, q.CriteriaDescription, q.CriteriaManufacturer, q.CriteriaProductForm, 
                       q.CriteriaPriceMin, q.CriteriaPriceMax, q.CriteriaPriceOp, q.CriteriaKeyFeature, q.CriteriaHowToUse,
                       ISNULL(q.CustomPrompt, N'') AS CustomPrompt,
                       ans.SelectedItemNos, ans.IsCorrect, ans.EarnedPoints
                FROM dbo.AssignmentQuestions q
                LEFT JOIN dbo.StudentAssignmentAnswers ans ON q.Id = ans.QuestionId AND ans.AttemptId = @AttemptId
                WHERE q.AssignmentId = @AssignmentId AND (q.TargetRole = @Role OR q.TargetRole = 'All')",
                new { AttemptId = id, AssignmentId = (int)attempt.AssignmentId, Role = studentRole })).ToList();

            var itemMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var adminItemDetails = new Dictionary<string, AssignmentResultItemDetail>(StringComparer.OrdinalIgnoreCase);
            var allCodes = details
                .SelectMany(d =>
                {
                    var selected = ((string?)d.SelectedItemNos ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
                    return isAdmin
                        ? selected.Concat(((string?)d.CorrectItemNo ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        : selected;
                })
                .Select(c => c.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (allCodes.Any())
            {
                var itemsInfo = await conn.QueryAsync<dynamic>(@"
                    SELECT No_,
                           ISNULL([Description], N'') AS Description,
                           ISNULL([Description 2], N'') AS DescriptionAr,
                           ISNULL([Active Ingredient], N'') AS ActiveIngredient,
                           ISNULL([Manufacturer Name], N'') AS Manufacturer,
                           ISNULL([Form Type], N'') AS FormType,
                           [Unit Price] AS UnitPrice,
                           ISNULL([Storage Instructions], N'') AS MainGroup,
                           ISNULL([Incentive value], N'') AS ItemGroup,
                           ISNULL([Color], N'') AS Subgroup,
                           ISNULL([Block Reason], N'') AS KeyFeature,
                           ISNULL([Original Vendor Item No_], N'') AS HowToUse
                    FROM dbo.Items WITH (NOLOCK)
                    WHERE No_ IN @Codes", new { Codes = allCodes });

                foreach (var it in itemsInfo)
                {
                    string code = ((string)(it.No_ ?? "")).Trim();
                    string desc = ((string)(it.Description ?? "")).Trim();
                    string mfr = ((string)(it.Manufacturer ?? "")).Trim();
                    decimal? price = it.UnitPrice as decimal?;
                    if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(desc))
                    {
                        string extra = "";
                        if (!string.IsNullOrEmpty(mfr)) extra += $" ({mfr}";
                        if (price.HasValue && price.Value > 0) extra += string.IsNullOrEmpty(extra) ? $" ({price.Value:0.##} EGP)" : $" | {price.Value:0.##} EGP)";
                        else if (!string.IsNullOrEmpty(extra)) extra += ")";
                        itemMap[code] = desc + extra;
                    }

                    if (isAdmin && !string.IsNullOrEmpty(code))
                    {
                        adminItemDetails[code] = new AssignmentResultItemDetail
                        {
                            Code = code,
                            Description = desc,
                            DescriptionAr = ((string)(it.DescriptionAr ?? "")).Trim(),
                            ActiveIngredient = ((string)(it.ActiveIngredient ?? "")).Trim(),
                            Manufacturer = mfr,
                            FormType = ((string)(it.FormType ?? "")).Trim(),
                            UnitPrice = price,
                            MainGroup = ((string)(it.MainGroup ?? "")).Trim(),
                            Group = ((string)(it.ItemGroup ?? "")).Trim(),
                            Subgroup = ((string)(it.Subgroup ?? "")).Trim(),
                            KeyFeature = ((string)(it.KeyFeature ?? "")).Trim(),
                            HowToUse = ((string)(it.HowToUse ?? "")).Trim()
                        };
                    }
                }
            }

            int? prevAttemptId = null;
            int? nextAttemptId = null;
            int attemptPos = 0;
            int totalCompletedAttempts = 0;
            if (isAdmin)
            {
                var orderedAttemptIds = (await conn.QueryAsync<int>(@"
                    WITH LatestCompleted AS (
                        SELECT sa.Id, sa.UserId,
                               ROW_NUMBER() OVER (PARTITION BY sa.UserId ORDER BY sa.Id DESC) AS rn
                        FROM dbo.StudentAssignmentAttempts sa WITH (NOLOCK)
                        WHERE sa.AssignmentId = @AssignmentId AND sa.Status = 'Completed'
                    )
                    SELECT lc.Id
                    FROM LatestCompleted lc
                    INNER JOIN dbo.AspNetUsers u WITH (NOLOCK) ON lc.UserId = u.Id
                    WHERE lc.rn = 1
                    ORDER BY u.FullName, lc.Id DESC",
                    new { AssignmentId = (int)attempt.AssignmentId })).ToList();

                totalCompletedAttempts = orderedAttemptIds.Count;
                int idx = orderedAttemptIds.IndexOf(id);
                if (idx >= 0)
                {
                    attemptPos = idx + 1;
                    if (idx > 0) prevAttemptId = orderedAttemptIds[idx - 1];
                    if (idx < orderedAttemptIds.Count - 1) nextAttemptId = orderedAttemptIds[idx + 1];
                }
            }

            ViewBag.Attempt = attempt;
            ViewBag.StudentRole = studentRole;
            ViewBag.IsAdmin = isAdmin;
            ViewBag.CurrentUserId = userId;
            ViewBag.ItemMap = itemMap;
            ViewBag.AdminItemDetails = adminItemDetails;
            ViewBag.PrevAttemptId = prevAttemptId;
            ViewBag.NextAttemptId = nextAttemptId;
            ViewBag.AttemptPos = attemptPos;
            ViewBag.TotalCompletedAttempts = totalCompletedAttempts;

            return View(details);
        }

        public class SaveAssignmentFeedbackDto
        {
            public int AttemptId { get; set; }
            public string? Comment { get; set; }
        }

        [HttpPost("Assignments/SaveFeedback")]
        [Authorize(Roles = "Admin,HR,Human Resources,Branch Manager,Branch Supervisor,SoftSkills Specialist")]
        public async Task<IActionResult> SaveFeedback([FromBody] SaveAssignmentFeedbackDto model)
        {
            if (model == null || model.AttemptId <= 0)
                return BadRequest(new { success = false, message = "بيانات غير صالحة." });

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await EnsureAssignmentFeedbackColumnsAsync(conn);

                var userName = User.Identity?.Name ?? User.FindFirst(ClaimTypes.Name)?.Value ?? "Admin";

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
                return Json(new { success = false, message = "حدث خطأ: " + ex.Message });
            }
        }

        [HttpGet("Assignments/SearchItems")]
        public async Task<IActionResult> SearchItems(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return Json(new List<object>());
            using var conn = new SqlConnection(_connectionString);
            await EnsureAssignmentFeedbackColumnsAsync(conn);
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
    }

    public class SubmitAssignmentDto
    {
        public int AttemptId { get; set; }
        public List<SubmitAnswerDto> Answers { get; set; } = new();
    }

    public class SubmitAnswerDto
    {
        public int QuestionId { get; set; }
        public string SelectedItemNos { get; set; }
    }

    public class AssignmentResultItemDetail
    {
        public string Code { get; set; } = "";
        public string Description { get; set; } = "";
        public string DescriptionAr { get; set; } = "";
        public string ActiveIngredient { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        public string FormType { get; set; } = "";
        public decimal? UnitPrice { get; set; }
        public string MainGroup { get; set; } = "";
        public string Group { get; set; } = "";
        public string Subgroup { get; set; } = "";
        public string KeyFeature { get; set; } = "";
        public string HowToUse { get; set; } = "";
    }
}
