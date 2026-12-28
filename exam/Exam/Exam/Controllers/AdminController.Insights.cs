using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Exam.Controllers
{
    public partial class AdminController
    {
        private static async Task EnsureTimedAccessLinksTableAsync(SqlConnection conn)
        {
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.TimedAccessLinks', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.TimedAccessLinks (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Token NVARCHAR(64) NOT NULL,
                        TargetType NVARCHAR(30) NOT NULL,
                        TargetId INT NOT NULL,
                        Title NVARCHAR(300) NULL,
                        ExpiresAt DATETIME2 NOT NULL,
                        IsRevoked BIT NOT NULL DEFAULT 0,
                        CreatedBy NVARCHAR(200) NULL,
                        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE UNIQUE INDEX UX_TimedAccessLinks_Token ON dbo.TimedAccessLinks(Token);
                END");
        }

        [HttpGet("Admin/GetTimedLinkTargets")]
        public async Task<IActionResult> GetTimedLinkTargets(string targetType = "Assignment")
        {
            using var conn = new SqlConnection(_connectionString);
            if (string.Equals(targetType, "Quiz", StringComparison.OrdinalIgnoreCase))
            {
                var quizzes = await conn.QueryAsync<dynamic>(@"
                    SELECT TOP 100 e.Id, e.Title, ISNULL(w.WaveName, N'') AS WaveName
                    FROM dbo.Exams e WITH (NOLOCK)
                    LEFT JOIN dbo.TrainingWaves w WITH (NOLOCK) ON e.WaveId = w.Id
                    WHERE ISNULL(e.IsQuiz, 0) = 1 OR e.Title LIKE '%Quiz%'
                    ORDER BY e.Id DESC");
                return Json(quizzes.Select(x => new { id = (int)x.Id, title = (string)(x.Title ?? ""), waveName = (string)(x.WaveName ?? "") }));
            }
            var assigns = await conn.QueryAsync<dynamic>(@"
                SELECT TOP 100 a.Id, a.Title, ISNULL(w.WaveName, N'') AS WaveName
                FROM dbo.Assignments a WITH (NOLOCK)
                LEFT JOIN dbo.TrainingWaves w WITH (NOLOCK) ON a.WaveId = w.Id
                ORDER BY a.Id DESC");
            return Json(assigns.Select(x => new { id = (int)x.Id, title = (string)(x.Title ?? ""), waveName = (string)(x.WaveName ?? "") }));
        }

        [HttpGet("Admin/GetTimedAccessLinks")]
        public async Task<IActionResult> GetTimedAccessLinks(string? targetType = null, int? targetId = null)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureTimedAccessLinksTableAsync(conn);
            var rows = await conn.QueryAsync<dynamic>(@"
                SELECT Id, Token, TargetType, TargetId, ISNULL(Title, N'') AS Title, ExpiresAt, IsRevoked, ISNULL(CreatedBy, N'') AS CreatedBy, CreatedAt
                FROM dbo.TimedAccessLinks WITH (NOLOCK)
                WHERE (@TargetType IS NULL OR TargetType = @TargetType)
                  AND (@TargetId IS NULL OR @TargetId <= 0 OR TargetId = @TargetId)
                ORDER BY Id DESC",
                new { TargetType = string.IsNullOrWhiteSpace(targetType) ? null : targetType.Trim(), TargetId = targetId });

            string baseUrl = $"{Request.Scheme}://{Request.Host}";
            var now = DateTime.Now;
            var list = rows.Select(x =>
            {
                DateTime exp = (DateTime)x.ExpiresAt;
                bool revoked = x.IsRevoked != null && (bool)x.IsRevoked;
                return new
                {
                    id = (int)x.Id,
                    token = (string)x.Token,
                    url = $"{baseUrl}/go/{x.Token}",
                    targetType = (string)x.TargetType,
                    targetId = (int)x.TargetId,
                    title = (string)x.Title,
                    expiresAt = exp.ToString("yyyy-MM-dd HH:mm"),
                    isRevoked = revoked,
                    isExpired = !revoked && now > exp,
                    createdBy = (string)x.CreatedBy,
                    createdAt = ((DateTime)x.CreatedAt).ToString("yyyy-MM-dd HH:mm")
                };
            }).ToList();

            return Json(list);
        }

        [HttpPost("Admin/CreateTimedAccessLink")]
        public async Task<IActionResult> CreateTimedAccessLink([FromBody] CreateTimedAccessLinkDto model)
        {
            if (model == null || model.TargetId <= 0 || string.IsNullOrWhiteSpace(model.TargetType))
                return Json(new { success = false, message = "يرجى اختيار الهدف وتاريخ الانتهاء." });

            if (!DateTime.TryParse(model.ExpiresAt, out var expiresAt) || expiresAt <= DateTime.Now)
                return Json(new { success = false, message = "يجب أن يكون تاريخ الانتهاء في المستقبل." });

            using var conn = new SqlConnection(_connectionString);
            await EnsureTimedAccessLinksTableAsync(conn);

            string targetType = string.Equals(model.TargetType.Trim(), "Quiz", StringComparison.OrdinalIgnoreCase) ? "Quiz" : "Assignment";
            string title = (model.Title ?? "").Trim();
            if (string.IsNullOrEmpty(title))
            {
                title = targetType == "Quiz"
                    ? (await conn.QueryFirstOrDefaultAsync<string>("SELECT Title FROM dbo.Exams WITH (NOLOCK) WHERE Id = @Id", new { Id = model.TargetId }) ?? $"Quiz #{model.TargetId}")
                    : (await conn.QueryFirstOrDefaultAsync<string>("SELECT Title FROM dbo.Assignments WITH (NOLOCK) WHERE Id = @Id", new { Id = model.TargetId }) ?? $"Assignment #{model.TargetId}");
            }

            string token = Guid.NewGuid().ToString("N").Substring(0, 16);
            string createdBy = User?.Identity?.Name ?? "Admin";

            await conn.ExecuteAsync(@"
                INSERT INTO dbo.TimedAccessLinks (Token, TargetType, TargetId, Title, ExpiresAt, IsRevoked, CreatedBy)
                VALUES (@Token, @TargetType, @TargetId, @Title, @ExpiresAt, 0, @CreatedBy)",
                new { Token = token, TargetType = targetType, TargetId = model.TargetId, Title = title, ExpiresAt = expiresAt, CreatedBy = createdBy });

            string url = $"{Request.Scheme}://{Request.Host}/go/{token}";
            return Json(new { success = true, token, url, expiresAt = expiresAt.ToString("yyyy-MM-dd HH:mm") });
        }

        [HttpPost("Admin/RevokeTimedAccessLink")]
        public async Task<IActionResult> RevokeTimedAccessLink(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureTimedAccessLinksTableAsync(conn);
            await conn.ExecuteAsync("UPDATE dbo.TimedAccessLinks SET IsRevoked = 1 WHERE Id = @Id", new { Id = id });
            return Json(new { success = true });
        }

        [HttpPost("Admin/DeleteTimedAccessLink")]
        public async Task<IActionResult> DeleteTimedAccessLink(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureTimedAccessLinksTableAsync(conn);
            await conn.ExecuteAsync("DELETE FROM dbo.TimedAccessLinks WHERE Id = @Id", new { Id = id });
            return Json(new { success = true });
        }

        private async Task<(string WaveName, List<dynamic> Assignments, List<dynamic> Trainees, Dictionary<(string UserId, int AssignmentId), (string Status, decimal? Score)> AttemptMap)>
            BuildWaveAssignmentsMatrixDataAsync(SqlConnection conn, int waveId)
        {
            var waveName = await conn.QueryFirstOrDefaultAsync<string>(
                "SELECT WaveName FROM dbo.TrainingWaves WITH (NOLOCK) WHERE Id = @WaveId",
                new { WaveId = waveId }) ?? $"Wave #{waveId}";

            var assignments = (await conn.QueryAsync<dynamic>(@"
                SELECT Id, Title,
                       ISNULL(PharmacistMaxScore, 0) AS PharmacistMaxScore,
                       ISNULL(AssistantMaxScore, 0) AS AssistantMaxScore,
                       ScheduledStartTime, ScheduledEndTime
                FROM dbo.Assignments WITH (NOLOCK)
                WHERE WaveId = @WaveId
                ORDER BY ScheduledStartTime ASC, Id ASC",
                new { WaveId = waveId })).ToList();

            var trainees = (await conn.QueryAsync<dynamic>(@"
                SELECT DISTINCT
                    u.Id AS UserId,
                    ISNULL(u.FullName, u.UserName) AS FullName,
                    ISNULL(u.UserCode, N'') AS UserCode,
                    ISNULL(u.Email, N'') AS Email,
                    ISNULL(b.BranchName, N'-') AS BranchName,
                    ISNULL((
                        SELECT TOP 1 r.Name
                        FROM dbo.AspNetUserRoles ur WITH (NOLOCK)
                        INNER JOIN dbo.AspNetRoles r WITH (NOLOCK) ON ur.RoleId = r.Id
                        WHERE ur.UserId = u.Id
                        ORDER BY CASE WHEN r.Name IN ('Pharmacist', 'Assistant') THEN 0 ELSE 1 END
                    ), N'Pharmacist') AS RoleName
                FROM dbo.UserWaves uw WITH (NOLOCK)
                INNER JOIN dbo.AspNetUsers u WITH (NOLOCK) ON uw.UserId = u.Id
                LEFT JOIN dbo.Branches b WITH (NOLOCK) ON u.BranchId = b.Id
                WHERE uw.WaveId = @WaveId
                  AND ISNULL(uw.IsDeactivated, 0) = 0
                  AND ISNULL(uw.IsActive, 1) = 1
                  AND ISNULL(uw.ApprovalStatus, 'Approved') = 'Approved'
                ORDER BY ISNULL(u.FullName, u.UserName) ASC",
                new { WaveId = waveId })).ToList();

            var attemptMap = new Dictionary<(string, int), (string, decimal?)>();
            if (assignments.Any())
            {
                var assignmentIds = assignments.Select(a => (int)a.Id).ToList();
                var attempts = await conn.QueryAsync<dynamic>(@"
                    WITH Ranked AS (
                        SELECT UserId, AssignmentId, Status, Score,
                               ROW_NUMBER() OVER (
                                   PARTITION BY UserId, AssignmentId
                                   ORDER BY CASE WHEN Status = 'Completed' THEN 1 WHEN Status = 'InProgress' THEN 2 ELSE 3 END, Id DESC
                               ) AS rn
                        FROM dbo.StudentAssignmentAttempts WITH (NOLOCK)
                        WHERE AssignmentId IN @AssignmentIds
                    )
                    SELECT UserId, AssignmentId, Status, Score
                    FROM Ranked
                    WHERE rn = 1",
                    new { AssignmentIds = assignmentIds });

                foreach (var att in attempts)
                {
                    string uid = (string)att.UserId;
                    int aid = (int)att.AssignmentId;
                    string st = (string)(att.Status ?? "Not Started");
                    decimal? sc = att.Score != null ? Convert.ToDecimal(att.Score) : (decimal?)null;
                    attemptMap[(uid, aid)] = (st, sc);
                }
            }

            return (waveName, assignments, trainees, attemptMap);
        }

        [HttpGet("Admin/GetWaveAssignmentsMatrix")]
        public async Task<IActionResult> GetWaveAssignmentsMatrix(int waveId)
        {
            if (waveId <= 0) return BadRequest(new { message = "Invalid Wave ID." });
            using var conn = new SqlConnection(_connectionString);
            var (waveName, assignments, trainees, attemptMap) = await BuildWaveAssignmentsMatrixDataAsync(conn, waveId);

            var assignDtos = assignments.Select(a => new
            {
                id = (int)a.Id,
                title = (string)(a.Title ?? ""),
                pharmacistMaxScore = Convert.ToDecimal(a.PharmacistMaxScore),
                assistantMaxScore = Convert.ToDecimal(a.AssistantMaxScore),
                startTime = a.ScheduledStartTime != null ? ((DateTime)a.ScheduledStartTime).ToString("yyyy-MM-dd") : "-",
                endTime = a.ScheduledEndTime != null ? ((DateTime)a.ScheduledEndTime).ToString("yyyy-MM-dd") : "-"
            }).ToList();

            var rows = trainees.Select(t =>
            {
                string uid = (string)t.UserId;
                string role = (string)(t.RoleName ?? "Pharmacist");
                bool isAssistant = role.ToLower().Contains("assistant") || role.Contains("مساعد");

                decimal totalScore = 0;
                decimal totalMax = 0;
                int completedCount = 0;
                int applicableCount = 0;

                var scores = assignments.Select(a =>
                {
                    int aid = (int)a.Id;
                    decimal maxScore = isAssistant ? Convert.ToDecimal(a.AssistantMaxScore) : Convert.ToDecimal(a.PharmacistMaxScore);
                    if (maxScore <= 0)
                    {
                        return new { assignmentId = aid, applicable = false, status = "N/A", score = (decimal?)null, maxScore = 0m };
                    }
                    applicableCount++;
                    totalMax += maxScore;

                    if (attemptMap.TryGetValue((uid, aid), out var att))
                    {
                        if (string.Equals(att.Status, "Completed", StringComparison.OrdinalIgnoreCase))
                        {
                            completedCount++;
                            decimal val = att.Score ?? 0m;
                            totalScore += val;
                            return new { assignmentId = aid, applicable = true, status = "Completed", score = (decimal?)val, maxScore };
                        }
                        return new { assignmentId = aid, applicable = true, status = att.Status, score = (decimal?)null, maxScore };
                    }
                    return new { assignmentId = aid, applicable = true, status = "Not Started", score = (decimal?)null, maxScore };
                }).ToList();

                double pct = totalMax > 0 ? Math.Round((double)(totalScore / totalMax) * 100.0, 1) : 0.0;
                return new
                {
                    userCode = (string)t.UserCode,
                    fullName = (string)t.FullName,
                    email = (string)t.Email,
                    roleName = role,
                    branchName = (string)t.BranchName,
                    completedCount,
                    applicableCount,
                    totalScore,
                    totalMax,
                    percentage = pct,
                    scores
                };
            }).ToList();

            return Json(new { waveName, assignments = assignDtos, rows });
        }

        [HttpGet("Admin/ExportWaveAssignmentsMatrixExcel")]
        public async Task<IActionResult> ExportWaveAssignmentsMatrixExcel(int waveId)
        {
            if (waveId <= 0) return BadRequest("Invalid Wave ID.");
            using var conn = new SqlConnection(_connectionString);
            var (waveName, assignments, trainees, attemptMap) = await BuildWaveAssignmentsMatrixDataAsync(conn, waveId);

            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var ws = workbook.Worksheets.Add("Assignments Gradebook");
            int totalCols = 4 + assignments.Count + 4;

            ws.Range(1, 1, 1, totalCols).Merge();
            var titleCell = ws.Cell(1, 1);
            titleCell.Value = $"ELTARSHOUBI TRAINING ACADEMY  |  {waveName} — Assignments Gradebook";
            titleCell.Style.Font.Bold = true;
            titleCell.Style.Font.FontSize = 14;
            titleCell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
            titleCell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#0F766E");
            titleCell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            titleCell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
            ws.Row(1).Height = 30;

            ws.Range(2, 1, 2, totalCols).Merge();
            var metaCell = ws.Cell(2, 1);
            metaCell.Value = $"Generated: {DateTime.Now:yyyy-MM-dd HH:mm}   |   Approved Trainees: {trainees.Count}   |   Total Assignments: {assignments.Count}";
            metaCell.Style.Font.FontSize = 10;
            metaCell.Style.Font.Bold = true;
            metaCell.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#334155");
            metaCell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#F1F5F9");
            metaCell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            metaCell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
            ws.Row(2).Height = 22;

            int headerRow = 4;
            ws.Row(headerRow).Height = 34;
            var headers = new List<string> { "Code", "Trainee Name", "Role", "Branch" };
            foreach (var a in assignments)
            {
                decimal pMax = Convert.ToDecimal(a.PharmacistMaxScore);
                decimal aMax = Convert.ToDecimal(a.AssistantMaxScore);
                string maxTag = pMax == aMax ? $"{pMax:0.##}" : $"P:{pMax:0.##}/A:{aMax:0.##}";
                headers.Add($"{a.Title}\n(Max: {maxTag})");
            }
            headers.AddRange(new[] { "Completed", "Total Score", "Max Score", "Percentage %" });

            for (int c = 0; c < headers.Count; c++)
            {
                var cell = ws.Cell(headerRow, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontSize = 10;
                cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1E293B");
                cell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                cell.Style.Alignment.WrapText = true;
                cell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                cell.Style.Border.OutsideBorderColor = ClosedXML.Excel.XLColor.FromHtml("#475569");
            }

            int currentRow = headerRow;
            var assignCompletedCounts = new int[assignments.Count];
            var assignScoreSums = new decimal[assignments.Count];
            double pctSum = 0;

            foreach (var t in trainees)
            {
                currentRow++;
                ws.Row(currentRow).Height = 22;
                string uid = (string)t.UserId;
                string role = (string)(t.RoleName ?? "Pharmacist");
                bool isAssistant = role.ToLower().Contains("assistant") || role.Contains("مساعد");
                bool isEven = (currentRow - headerRow) % 2 == 0;
                var rowBg = ClosedXML.Excel.XLColor.FromHtml(isEven ? "#F8FAFC" : "#FFFFFF");

                ws.Cell(currentRow, 1).Value = (string)t.UserCode;
                ws.Cell(currentRow, 2).Value = (string)t.FullName;
                ws.Cell(currentRow, 3).Value = role;
                ws.Cell(currentRow, 4).Value = (string)t.BranchName;

                for (int c = 1; c <= 4; c++)
                {
                    var cell = ws.Cell(currentRow, c);
                    cell.Style.Fill.BackgroundColor = rowBg;
                    cell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                    cell.Style.Alignment.Horizontal = c == 2 ? ClosedXML.Excel.XLAlignmentHorizontalValues.Left : ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                    cell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = ClosedXML.Excel.XLColor.FromHtml("#E2E8F0");
                    if (c == 1) cell.Style.Font.Bold = true;
                }

                decimal totalScore = 0;
                decimal totalMax = 0;
                int completedCount = 0;
                int applicableCount = 0;

                for (int i = 0; i < assignments.Count; i++)
                {
                    var a = assignments[i];
                    int aid = (int)a.Id;
                    var cell = ws.Cell(currentRow, 5 + i);
                    cell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                    cell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                    cell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    cell.Style.Border.OutsideBorderColor = ClosedXML.Excel.XLColor.FromHtml("#E2E8F0");

                    decimal maxScore = isAssistant ? Convert.ToDecimal(a.AssistantMaxScore) : Convert.ToDecimal(a.PharmacistMaxScore);
                    if (maxScore <= 0)
                    {
                        cell.Value = "N/A";
                        cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#F1F5F9");
                        cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#94A3B8");
                        continue;
                    }

                    applicableCount++;
                    totalMax += maxScore;

                    if (attemptMap.TryGetValue((uid, aid), out var att))
                    {
                        if (string.Equals(att.Status, "Completed", StringComparison.OrdinalIgnoreCase))
                        {
                            completedCount++;
                            decimal val = att.Score ?? 0m;
                            totalScore += val;
                            assignCompletedCounts[i]++;
                            assignScoreSums[i] += val;

                            cell.Value = val;
                            cell.Style.NumberFormat.Format = "0.##";
                            cell.Style.Font.Bold = true;
                            cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#ECFDF5");
                            cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#065F46");
                        }
                        else
                        {
                            cell.Value = "In Progress";
                            cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#FFFBEB");
                            cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#92400E");
                            cell.Style.Font.FontSize = 9;
                        }
                    }
                    else
                    {
                        cell.Value = "Not Started";
                        cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#FFF1F2");
                        cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml("#BE123C");
                        cell.Style.Font.FontSize = 9;
                    }
                }

                int sumStartCol = 5 + assignments.Count;
                double pct = totalMax > 0 ? (double)(totalScore / totalMax) : 0.0;
                pctSum += pct;

                var cComp = ws.Cell(currentRow, sumStartCol);
                cComp.Value = $"{completedCount} / {applicableCount}";
                cComp.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cComp.Style.Fill.BackgroundColor = rowBg;
                cComp.Style.Font.Bold = true;

                var cTot = ws.Cell(currentRow, sumStartCol + 1);
                cTot.Value = totalScore;
                cTot.Style.NumberFormat.Format = "0.##";
                cTot.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cTot.Style.Fill.BackgroundColor = rowBg;
                cTot.Style.Font.Bold = true;

                var cMax = ws.Cell(currentRow, sumStartCol + 2);
                cMax.Value = totalMax;
                cMax.Style.NumberFormat.Format = "0.##";
                cMax.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cMax.Style.Fill.BackgroundColor = rowBg;

                var cPct = ws.Cell(currentRow, sumStartCol + 3);
                cPct.Value = pct;
                cPct.Style.NumberFormat.Format = "0.0%";
                cPct.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
                cPct.Style.Font.Bold = true;
                cPct.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml(pct >= 0.75 ? "#DCFCE7" : pct >= 0.50 ? "#DBEAFE" : "#FEE2E2");
                cPct.Style.Font.FontColor = ClosedXML.Excel.XLColor.FromHtml(pct >= 0.75 ? "#166534" : pct >= 0.50 ? "#1E40AF" : "#991B1B");

                for (int c = sumStartCol; c <= sumStartCol + 3; c++)
                {
                    ws.Cell(currentRow, c).Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                    ws.Cell(currentRow, c).Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    ws.Cell(currentRow, c).Style.Border.OutsideBorderColor = ClosedXML.Excel.XLColor.FromHtml("#E2E8F0");
                }
            }

            currentRow++;
            ws.Row(currentRow).Height = 24;
            ws.Range(currentRow, 1, currentRow, 4).Merge();
            ws.Cell(currentRow, 1).Value = "Average Score (Completed)";
            ws.Cell(currentRow, 1).Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            for (int i = 0; i < assignments.Count; i++)
            {
                var avgCell = ws.Cell(currentRow, 5 + i);
                if (assignCompletedCounts[i] > 0)
                {
                    avgCell.Value = Math.Round(assignScoreSums[i] / assignCompletedCounts[i], 2);
                    avgCell.Style.NumberFormat.Format = "0.##";
                }
                else
                {
                    avgCell.Value = "-";
                }
                avgCell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            }
            int sCol = 5 + assignments.Count;
            ws.Cell(currentRow, sCol + 3).Value = trainees.Count > 0 ? pctSum / trainees.Count : 0.0;
            ws.Cell(currentRow, sCol + 3).Style.NumberFormat.Format = "0.0%";
            ws.Cell(currentRow, sCol + 3).Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            for (int c = 1; c <= totalCols; c++)
            {
                var fCell = ws.Cell(currentRow, c);
                fCell.Style.Font.Bold = true;
                fCell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#E2E8F0");
                fCell.Style.Alignment.Vertical = ClosedXML.Excel.XLAlignmentVerticalValues.Center;
                fCell.Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                fCell.Style.Border.OutsideBorderColor = ClosedXML.Excel.XLColor.FromHtml("#CBD5E1");
            }

            ws.SheetView.FreezeRows(headerRow);
            ws.SheetView.FreezeColumns(2);
            ws.Range(headerRow, 1, Math.Max(headerRow, currentRow - 1), totalCols).SetAutoFilter();
            ws.Columns().AdjustToContents();
            ws.Column(2).Width = Math.Max(ws.Column(2).Width, 28);

            var ws2 = workbook.Worksheets.Add("Assignments Summary");
            ws2.Cell(1, 1).Value = $"{waveName} — Assignments Summary";
            ws2.Range(1, 1, 1, 6).Merge();
            ws2.Cell(1, 1).Style.Font.Bold = true;
            ws2.Cell(1, 1).Style.Font.FontSize = 13;
            ws2.Cell(1, 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
            ws2.Cell(1, 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1E293B");
            ws2.Row(1).Height = 26;

            string[] sHeaders = { "Assignment Title", "Start Time", "End Time", "Pharm Max", "Assist Max", "Completed" };
            for (int i = 0; i < sHeaders.Length; i++)
            {
                var hc = ws2.Cell(3, i + 1);
                hc.Value = sHeaders[i];
                hc.Style.Font.Bold = true;
                hc.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                hc.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#0F766E");
                hc.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            }
            for (int i = 0; i < assignments.Count; i++)
            {
                var a = assignments[i];
                int r = 4 + i;
                ws2.Cell(r, 1).Value = (string)(a.Title ?? "");
                ws2.Cell(r, 2).Value = a.ScheduledStartTime != null ? ((DateTime)a.ScheduledStartTime).ToString("yyyy-MM-dd HH:mm") : "-";
                ws2.Cell(r, 3).Value = a.ScheduledEndTime != null ? ((DateTime)a.ScheduledEndTime).ToString("yyyy-MM-dd HH:mm") : "-";
                ws2.Cell(r, 4).Value = Convert.ToDecimal(a.PharmacistMaxScore);
                ws2.Cell(r, 5).Value = Convert.ToDecimal(a.AssistantMaxScore);
                ws2.Cell(r, 6).Value = assignCompletedCounts[i];
            }
            ws2.Columns().AdjustToContents();

            using var stream = new System.IO.MemoryStream();
            workbook.SaveAs(stream);
            var safeName = string.Join("_", waveName.Split(System.IO.Path.GetInvalidFileNameChars()));
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{safeName}_Assignments_Gradebook.xlsx");
        }

        [HttpGet("Admin/GetBranchLeaderboardAndAlerts")]
        public async Task<IActionResult> GetBranchLeaderboardAndAlerts(int waveId)
        {
            if (waveId <= 0) return BadRequest(new { message = "Invalid Wave ID." });
            using var conn = new SqlConnection(_connectionString);
            var (waveName, assignments, trainees, attemptMap) = await BuildWaveAssignmentsMatrixDataAsync(conn, waveId);

            var branchAgg = new Dictionary<string, (int Trainees, int Expected, int Completed, decimal ScoreSum, decimal MaxSum, List<object> Overdue)>(StringComparer.OrdinalIgnoreCase);

            foreach (var t in trainees)
            {
                string uid = (string)t.UserId;
                string branch = string.IsNullOrWhiteSpace((string?)t.BranchName) ? "Global" : (string)t.BranchName;
                string role = (string)(t.RoleName ?? "Pharmacist");
                bool isAssistant = role.ToLower().Contains("assistant") || role.Contains("مساعد");

                if (!branchAgg.TryGetValue(branch, out var agg))
                    agg = (0, 0, 0, 0m, 0m, new List<object>());

                agg.Trainees++;
                var missingTitles = new List<string>();

                foreach (var a in assignments)
                {
                    int aid = (int)a.Id;
                    decimal maxScore = isAssistant ? Convert.ToDecimal(a.AssistantMaxScore) : Convert.ToDecimal(a.PharmacistMaxScore);
                    if (maxScore <= 0) continue;

                    agg.Expected++;
                    agg.MaxSum += maxScore;

                    if (attemptMap.TryGetValue((uid, aid), out var att) && string.Equals(att.Status, "Completed", StringComparison.OrdinalIgnoreCase))
                    {
                        agg.Completed++;
                        agg.ScoreSum += (att.Score ?? 0m);
                    }
                    else
                    {
                        missingTitles.Add((string)(a.Title ?? ""));
                    }
                }

                if (missingTitles.Any())
                {
                    agg.Overdue.Add(new
                    {
                        userCode = (string)t.UserCode,
                        fullName = (string)t.FullName,
                        roleName = role,
                        branchName = branch,
                        missingCount = missingTitles.Count,
                        missingTitles = string.Join("، ", missingTitles.Take(3)) + (missingTitles.Count > 3 ? $" (+{missingTitles.Count - 3})" : "")
                    });
                }

                branchAgg[branch] = agg;
            }

            var leaderboard = branchAgg.Select(kv =>
            {
                var v = kv.Value;
                double completionPct = v.Expected > 0 ? Math.Round((double)v.Completed / v.Expected * 100.0, 1) : 0.0;
                double avgScorePct = v.MaxSum > 0 ? Math.Round((double)(v.ScoreSum / v.MaxSum) * 100.0, 1) : 0.0;
                return new
                {
                    branchName = kv.Key,
                    traineesCount = v.Trainees,
                    expectedCount = v.Expected,
                    completedCount = v.Completed,
                    overdueCount = v.Overdue.Count,
                    completionPct,
                    avgScorePct
                };
            })
            .OrderByDescending(x => x.completionPct)
            .ThenByDescending(x => x.avgScorePct)
            .ToList();

            var allOverdue = branchAgg.Values.SelectMany(v => v.Overdue).ToList();
            return Json(new { waveName, leaderboard, overdueTrainees = allOverdue });
        }

        [HttpGet("Admin/GetAssignmentWeaknessAnalytics")]
        public async Task<IActionResult> GetAssignmentWeaknessAnalytics(int waveId)
        {
            if (waveId <= 0) return BadRequest(new { message = "Invalid Wave ID." });
            using var conn = new SqlConnection(_connectionString);

            var rows = await conn.QueryAsync<dynamic>(@"
                SELECT
                    q.Id AS QuestionId,
                    a.Title AS AssignmentTitle,
                    q.QuestionType,
                    q.TargetRole,
                    q.Points,
                    ISNULL(q.CustomPrompt, N'') AS CustomPrompt,
                    ISNULL(q.CriteriaActiveIngredient, N'') AS CriteriaActiveIngredient,
                    ISNULL(q.CategoryName, N'') AS CategoryName,
                    ISNULL(q.SubcategoryName, N'') AS SubcategoryName,
                    COUNT(ans.Id) AS TotalAnswers,
                    SUM(CASE WHEN ISNULL(ans.IsCorrect, 0) = 0 THEN 1 ELSE 0 END) AS WrongAnswers,
                    AVG(CAST(ISNULL(ans.EarnedPoints, 0) AS FLOAT)) AS AvgEarnedPoints
                FROM dbo.AssignmentQuestions q WITH (NOLOCK)
                INNER JOIN dbo.Assignments a WITH (NOLOCK) ON q.AssignmentId = a.Id
                INNER JOIN dbo.StudentAssignmentAnswers ans WITH (NOLOCK) ON ans.QuestionId = q.Id
                INNER JOIN dbo.StudentAssignmentAttempts att WITH (NOLOCK) ON ans.AttemptId = att.Id AND att.Status = 'Completed'
                WHERE a.WaveId = @WaveId
                GROUP BY q.Id, a.Title, q.QuestionType, q.TargetRole, q.Points, q.CustomPrompt, q.CriteriaActiveIngredient, q.CategoryName, q.SubcategoryName
                HAVING COUNT(ans.Id) > 0
                ORDER BY (CAST(SUM(CASE WHEN ISNULL(ans.IsCorrect, 0) = 0 THEN 1 ELSE 0 END) AS FLOAT) / COUNT(ans.Id)) DESC, COUNT(ans.Id) DESC",
                new { WaveId = waveId });

            var list = rows.Select(x =>
            {
                int total = (int)x.TotalAnswers;
                int wrong = (int)x.WrongAnswers;
                double wrongPct = total > 0 ? Math.Round((double)wrong / total * 100.0, 1) : 0.0;
                string topicTag = !string.IsNullOrWhiteSpace((string)x.CriteriaActiveIngredient)
                    ? ((string)x.CriteriaActiveIngredient).Replace("||", " / ")
                    : (!string.IsNullOrWhiteSpace((string)x.SubcategoryName) ? $"{x.CategoryName} › {x.SubcategoryName}" : (string)x.QuestionType);

                return new
                {
                    questionId = (int)x.QuestionId,
                    assignmentTitle = (string)x.AssignmentTitle,
                    questionType = (string)x.QuestionType,
                    targetRole = (string)x.TargetRole,
                    points = Convert.ToDecimal(x.Points),
                    prompt = (string)x.CustomPrompt,
                    topicTag,
                    totalAnswers = total,
                    wrongAnswers = wrong,
                    wrongPct,
                    avgEarnedPoints = Math.Round((double)x.AvgEarnedPoints, 2)
                };
            }).ToList();

            return Json(list);
        }

        private static DateTime _githubCommitsCachedAt = DateTime.MinValue;
        private static List<object> _githubCommitsCache = new();

        [HttpGet("Admin/GetPlatformUpdates")]
        public async Task<IActionResult> GetPlatformUpdates()
        {
            const string latestVersion = "2026.12.28-1";

            var features = new[]
            {
                new
                {
                    version = "2026.12.28-1",
                    date = "2026-12-28",
                    badge = "جديد",
                    category = "Live ERP Sync & Items",
                    title = "مزامنة الأصناف بالوقت الدقيق + اختيار التاريخ + مزامنة Product Forms تلقائياً",
                    whereToFind = "Items → Sync Items / إدارة القوائم الثابتة",
                    summary = "دمج التاريخ والوقت من NAV مع إمكانية اختيار تاريخ البدء ومزامنة أشكال المستحضر تلقائياً.",
                    steps = new[]
                    {
                        "في Sync Items: اختر تلقائي، اليوم، منذ أمس، منذ أول أمس، آخر 7 أيام، أو أي تاريخ محدد.",
                        "يتم دمج Last Date Modified مع Last Time Modified لسحب أي تعديل تم في نفس اليوم فوراً.",
                        "قائمة Product Forms تتحدث تلقائياً من القيم الفريدة في جدول الأصناف بدون تكرار."
                    }
                },
                new
                {
                    version = "2026.12.27-1",
                    date = "2026-12-27",
                    badge = "جديد",
                    category = "Wave Assignments & Analytics",
                    title = "فلاتر متقدمة في جدول الـ Assignments",
                    whereToFind = "Wave Management → Wave Assignments",
                    summary = "إمكانية فلترة كل التكليفات بسرعة ودقة من أعلى الجدول.",
                    steps = new[]
                    {
                        "اختر الويف (Wave) أو اتركه على All Waves.",
                        "اختر الدور (Role): صيادلة فقط، مساعدين فقط، أو مشترك (Both).",
                        "اختر الكاتيجوري (Medical / Cosmo) وسيتم تحديث قائمة التوبيكات تلقائياً.",
                        "اختر التوبيك أو اضغط Reset Filters لإلغاء كل الفلاتر."
                    }
                },
                new
                {
                    version = "2026.12.27-1",
                    date = "2026-12-27",
                    badge = "جديد",
                    category = "Reporting & Excel",
                    title = "كشف درجات تكليفات الويف وتصدير Excel احترافي (Wave Gradebook)",
                    whereToFind = "Wave Assignments → زرار Wave Gradebook (تقرير درجات الويف)",
                    summary = "تقرير مجمّع يعرض درجات كل متدرب في جميع تكليفات الويف في مكان واحد.",
                    steps = new[]
                    {
                        "اضغط على زرار Wave Gradebook واختر الويف المطلوب.",
                        "شاهد درجة كل متدرب في كل Assignment، عدد التكليفات المكتملة، المجموع، والنسبة المئوية %.",
                        "اضغط Export Professional Excel لتحميل شيت Excel منسق بالألوان مع تجميد العناوين وملخص المتوسطات."
                    }
                },
                new
                {
                    version = "2026.12.27-1",
                    date = "2026-12-27",
                    badge = "جديد",
                    category = "Management Insights",
                    title = "لوحة أداء الفروع وتنبيهات المتأخرين + تقرير نقاط الضعف",
                    whereToFind = "Wave Assignments → زرار Insights & Leaderboard",
                    summary = "متابعة ترتيب الفروع، معرفة المتدربين المتأخرين، واكتشاف أصعب الأسئلة والمواد الفعالة.",
                    steps = new[]
                    {
                        "تاب Branch Leaderboard: يعرض ترتيب الفروع حسب نسبة إنجاز التكليفات ومتوسط الدرجات.",
                        "قائمة المتأخرين + زرار نسخ رسالة واتساب جاهزة لتذكير الزملاء بتسليم التكليفات المتبقية.",
                        "تاب Drug & Question Weakness: يوضح أكثر الأسئلة والمواد الفعالة التي يخطئ فيها المتدربون مع نسبة الخطأ."
                    }
                },
                new
                {
                    version = "2026.12.27-1",
                    date = "2026-12-27",
                    badge = "ميزة",
                    category = "Timed Access",
                    title = "الروابط المؤقتة (Expiring Links) + QR Code للكويزات",
                    whereToFind = "Wave Quizzes → أيقونة الرابط 🔗 أو زرار Expiring Link",
                    summary = "إنشاء رابط مباشر للكويز يعمل لفترة محددة فقط وينتهي تلقائياً بعد التاريخ والساعة المحددة.",
                    steps = new[]
                    {
                        "اختر الكويز وحدد تاريخ وساعة الانتهاء.",
                        "اضغط إنشاء ونسخ الرابط ليظهر الرابط المختصر (/go/...) ومعه QR Code جاهز للمشاركة."
                    }
                },
                new
                {
                    version = "2026.12.26-1",
                    date = "2026-12-26",
                    badge = "ميزة",
                    category = "Anti-Copying & UX",
                    title = "منع تكرار الصنف بين الزملاء + كارت Dynamics 365 + تنقل Previous/Next",
                    whereToFind = "Waves / Wave Assignments / صفحة مراجعة إجابات المتدرب",
                    summary = "تطوير تجربة المراجعة ومنع نقل نفس الأصناف بين المتدربين.",
                    steps = new[]
                    {
                        "في Type 1 و Type 3: لا يُسمح باختيار صنف سبق اختياره من زميل آخر في نفس الفرع أو أي فرع آخر.",
                        "اضغط Double-Click على أي صف في Waves أو Assignments لفتح كارت التفاصيل مع أزرار Previous و Next.",
                        "في صفحة نتيجة المتدرب للأدمن: تظهر بيانات الصنف الكاملة مع أزرار Previous/Next للتنقل بين المتدربين."
                    }
                }
            };

            if ((DateTime.UtcNow - _githubCommitsCachedAt).TotalMinutes > 10 || !_githubCommitsCache.Any())
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("EltarshoubiExamAdmin/1.0");
                    var jsonStr = await http.GetStringAsync("https://api.github.com/repos/omarreda1234/system-exam/commits?per_page=10");
                    using var doc = JsonDocument.Parse(jsonStr);
                    var parsed = new List<object>();
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string sha = el.GetProperty("sha").GetString() ?? "";
                        var commitObj = el.GetProperty("commit");
                        string msg = commitObj.GetProperty("message").GetString() ?? "";
                        var authorObj = commitObj.GetProperty("author");
                        string author = authorObj.GetProperty("name").GetString() ?? "";
                        string dateStr = authorObj.GetProperty("date").GetString() ?? "";
                        if (DateTime.TryParse(dateStr, out var dt)) dateStr = dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                        parsed.Add(new
                        {
                            sha = sha.Length > 7 ? sha.Substring(0, 7) : sha,
                            message = msg,
                            author,
                            date = dateStr
                        });
                    }
                    _githubCommitsCache = parsed;
                    _githubCommitsCachedAt = DateTime.UtcNow;
                }
                catch { }
            }

            return Json(new
            {
                latestVersion,
                features,
                commits = _githubCommitsCache
            });
        }
    }

    public class CreateTimedAccessLinkDto
    {
        public string TargetType { get; set; } = "Assignment";
        public int TargetId { get; set; }
        public string ExpiresAt { get; set; } = "";
        public string? Title { get; set; }
    }
}
