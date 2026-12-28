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
using System;
using Microsoft.AspNetCore.Http;

namespace Exam.Controllers
{
    public partial class AdminController
    {
        private static bool _certTrackingColumnsEnsured = false;

        private async Task EnsureCertificateTrackingColumnsAsync(SqlConnection conn)
        {
            if (_certTrackingColumnsEnsured) return;
            try
            {
                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'FileUploaded')
                        ALTER TABLE dbo.UserWaveCertificates ADD FileUploaded BIT NOT NULL CONSTRAINT DF_UWC_FileUploaded DEFAULT 0;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'UploadedAt')
                        ALTER TABLE dbo.UserWaveCertificates ADD UploadedAt DATETIME NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'FileName')
                        ALTER TABLE dbo.UserWaveCertificates ADD FileName NVARCHAR(260) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'FileData')
                        ALTER TABLE dbo.UserWaveCertificates ADD FileData VARBINARY(MAX) NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'IsDownloaded')
                        ALTER TABLE dbo.UserWaveCertificates ADD IsDownloaded BIT NOT NULL CONSTRAINT DF_UWC_IsDownloaded DEFAULT 0;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'DownloadedAt')
                        ALTER TABLE dbo.UserWaveCertificates ADD DownloadedAt DATETIME NULL;
                    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.UserWaveCertificates') AND name = 'DownloadCount')
                        ALTER TABLE dbo.UserWaveCertificates ADD DownloadCount INT NOT NULL CONSTRAINT DF_UWC_DownloadCount DEFAULT 0;
                ");
                _certTrackingColumnsEnsured = true;
            }
            catch { }
        }

        [HttpGet]
        public async Task<IActionResult> Certificates(int? waveId, int? examId = null, int? typeId = null, int? month = null, int? year = null, int? branchId = null)
        {
            var examTypes = (await _examService.GetAllExamTypesAsync())
                .Where(t => t.TypeName != null && t.TypeName.ToLower().Contains("wave"))
                .ToList();
            ViewBag.ExamTypes = examTypes;
            ViewBag.SelectedTypeId = typeId;
            ViewBag.SelectedMonth = month;
            ViewBag.SelectedYear = year;

            var branches = (await _examService.GetAllBranchesAsync()).OrderBy(b => b.BranchName).ToList();
            ViewBag.Branches = branches;
            ViewBag.SelectedBranchId = branchId;

            var allWaves = (await _examService.GetAllWavesAsync()).ToList();
            var waves = allWaves;

            // Apply year/month filters on Wave StartDate if provided
            if (year.HasValue && year.Value > 0)
            {
                waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Year == year.Value).ToList();
            }
            if (month.HasValue && month.Value > 0)
            {
                waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Month == month.Value).ToList();
            }

            ViewBag.Waves = waves;

            using var conn = new SqlConnection(_connectionString);
            await EnsureCertificateTrackingColumnsAsync(conn);

            int selectedWaveId = waveId ?? 0;
            if (selectedWaveId == 0)
            {
                if (examId.HasValue && examId.Value > 0)
                {
                    // Try to find the WaveId from the examId
                    selectedWaveId = await conn.QueryFirstOrDefaultAsync<int>(
                        "SELECT WaveId FROM Exams WHERE Id = @ExamId",
                        new { ExamId = examId.Value });
                }

                if (selectedWaveId == 0)
                {
                    selectedWaveId = waves.FirstOrDefault()?.Id ?? 0;
                }
            }

            ViewBag.SelectedWaveId = selectedWaveId;

            if (selectedWaveId == -1 || selectedWaveId > 0)
            {
                var waveIds = selectedWaveId == -1 ? waves.Select(w => w.Id).ToList() : new List<int> { selectedWaveId };

                if (!waveIds.Any())
                {
                    ViewBag.ExamTitle = selectedWaveId == -1 ? "All Waves" : "No Wave";
                    return View(new List<Exam.DTOs.ExamResultRowDto>());
                }

                string webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                string certsBaseDir = Path.Combine(webRoot, "uploads", "certificates");

                // Reconcile any physical PDF files uploaded in wave directories with UserWaveCertificates
                foreach (var wId in waveIds)
                {
                    string wDir = Path.Combine(certsBaseDir, wId.ToString());
                    if (Directory.Exists(wDir))
                    {
                        var diskFiles = Directory.GetFiles(wDir, "*.pdf", SearchOption.TopDirectoryOnly);
                        if (diskFiles.Length > 0)
                        {
                            var alreadyUploadedUsers = (await conn.QueryAsync<string>(
                                @"SELECT LTRIM(RTRIM(U.UserCode))
                                  FROM dbo.UserWaveCertificates UWC
                                  JOIN AspNetUsers U ON UWC.UserId = U.Id
                                  WHERE UWC.WaveId = @WaveId AND (ISNULL(UWC.FileUploaded, 0) = 1 OR UWC.FileData IS NOT NULL)",
                                new { WaveId = wId }
                            )).Where(c => !string.IsNullOrEmpty(c)).ToHashSet(StringComparer.OrdinalIgnoreCase);

                            foreach (var df in diskFiles)
                            {
                                try
                                {
                                    var fi = new FileInfo(df);
                                    if (fi.Length == 0) continue;
                                    string codeFromFile = Path.GetFileNameWithoutExtension(df).Trim();
                                    if (string.IsNullOrEmpty(codeFromFile) || alreadyUploadedUsers.Contains(codeFromFile)) continue;

                                    var matchedUser = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                                        SELECT TOP 1 U.Id, U.UserCode, UWC.Id AS CertRowId, UWC.FileUploaded, UWC.CertificateCode
                                        FROM AspNetUsers U
                                        LEFT JOIN dbo.UserWaveCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = @WaveId
                                        WHERE LTRIM(RTRIM(U.UserCode)) = @Code",
                                        new { Code = codeFromFile, WaveId = wId });

                                    if (matchedUser != null)
                                    {
                                        string uid = (string)matchedUser.Id;
                                        string uCodeStr = ((string)matchedUser.UserCode ?? codeFromFile).Trim();
                                        var wObj = allWaves.FirstOrDefault(x => x.Id == wId);
                                        string wName = wObj?.WaveName ?? "";
                                        DateTime wDate = wObj?.StartDate ?? DateTime.Now;
                                        string yearStr = wDate.Year.ToString();
                                        var digits = new string(wName.Where(char.IsDigit).ToArray());
                                        string waveNumStr = !string.IsNullOrEmpty(digits) ? digits.PadLeft(3, '0') : wId.ToString().PadLeft(3, '0');
                                        bool isOnline = wObj?.IsOnline ?? (wName.ToLower().Contains("online") || wName.Contains("أونلاين") || wName.Contains("اونلاين"));
                                        string modeCode = ExtractModeForSerial(wObj?.Mode, isOnline);
                                        string serialCode = !string.IsNullOrWhiteSpace((string)matchedUser.CertificateCode)
                                            ? (string)matchedUser.CertificateCode
                                            : $"WTTA-{yearStr}-{waveNumStr}-PB-{modeCode}-{uCodeStr}";

                                        var uwRow = await conn.QueryFirstOrDefaultAsync<int?>(
                                            "SELECT 1 FROM dbo.UserWaves WHERE UserId = @UserId AND WaveId = @WaveId",
                                            new { UserId = uid, WaveId = wId });
                                        if (uwRow == null)
                                        {
                                            await conn.ExecuteAsync(
                                                "INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive) VALUES (@UserId, @WaveId, GETDATE(), 1)",
                                                new { UserId = uid, WaveId = wId });
                                        }

                                        if (matchedUser.CertRowId == null)
                                        {
                                            byte[] bytes = await System.IO.File.ReadAllBytesAsync(df);
                                            await conn.ExecuteAsync(@"
                                                INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, EmailSent, Score, CreatedAt, FileUploaded, UploadedAt, FileName, FileData)
                                                VALUES (@UserId, @WaveId, @CertCode, 0, NULL, @CreatedAt, 1, @CreatedAt, @FileName, @FileData)",
                                                new { UserId = uid, WaveId = wId, CertCode = serialCode, CreatedAt = fi.LastWriteTime, FileName = fi.Name, FileData = bytes });
                                        }
                                        else if (matchedUser.FileUploaded == null || Convert.ToBoolean(matchedUser.FileUploaded) == false)
                                        {
                                            byte[] bytes = await System.IO.File.ReadAllBytesAsync(df);
                                            await conn.ExecuteAsync(@"
                                                UPDATE dbo.UserWaveCertificates
                                                SET FileUploaded = 1,
                                                    UploadedAt = ISNULL(UploadedAt, @UploadedAt),
                                                    FileName = ISNULL(FileName, @FileName),
                                                    FileData = ISNULL(FileData, @FileData),
                                                    CertificateCode = ISNULL(NULLIF(CertificateCode, ''), @CertCode)
                                                WHERE UserId = @UserId AND WaveId = @WaveId",
                                                new { UploadedAt = fi.LastWriteTime, FileName = fi.Name, FileData = bytes, CertCode = serialCode, UserId = uid, WaveId = wId });
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }

                var fallbackSql = @"
                    WITH UserRoles AS (
                        SELECT UR.UserId,
                               MAX(CASE WHEN LOWER(R.Name) = 'pharmacist' OR R.Name LIKE N'%صيدل%' THEN 1 ELSE 0 END) as IsPharmacist,
                               MAX(CASE WHEN LOWER(R.Name) = 'assistant' OR R.Name LIKE N'%مساعد%' THEN 1 ELSE 0 END) as IsAssistant,
                               MAX(R.Name) as RoleName
                        FROM AspNetUserRoles UR
                        JOIN AspNetRoles R ON UR.RoleId = R.Id
                        GROUP BY UR.UserId
                    ),
                    DistinctUserWaves AS (
                        SELECT UserId, WaveId,
                               ROW_NUMBER() OVER (PARTITION BY UserId, WaveId ORDER BY Id DESC) as rn
                        FROM dbo.UserWaves
                        WHERE WaveId IN @WaveIds AND IsActive = 1
                    ),
                    DistinctCertificates AS (
                        SELECT *,
                               ROW_NUMBER() OVER (
                                   PARTITION BY UserId, WaveId 
                                   ORDER BY 
                                       CASE WHEN ISNULL(FileUploaded, 0) = 1 THEN 1 ELSE 2 END,
                                       CASE WHEN CertificateCode IS NOT NULL AND CertificateCode <> '' THEN 1 ELSE 2 END,
                                       ISNULL(Score, 0) DESC,
                                       CreatedAt DESC,
                                       Id DESC
                               ) as rn
                        FROM dbo.UserWaveCertificates
                        WHERE WaveId IN @WaveIds
                    )
                    SELECT 
                        U.Id, 
                        ISNULL(U.FullName, U.UserName) as StudentName, 
                        U.Email as StudentEmail, 
                        N'Training Batch' as ExamName, 
                        N'Wave' as ExamType,
                        CASE 
                            WHEN UWC.CertificateCode IS NOT NULL THEN 'Completed'
                            ELSE 'Not Started' 
                        END as Status, 
                        ISNULL(UWC.Score, 0) as Score, 
                        CAST(0 AS DECIMAL(18,2)) as FinalScore, 
                        0 as DurationInMinutes, 
                        CASE WHEN UWC.CertificateCode IS NOT NULL THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END as IsPassed, 
                        UWC.CertificateCode as CertificateCode, 
                        ISNULL(UWC.EmailSent, 0) as EmailSent, 
                        0 as AttemptNumber, 
                        CONVERT(NVARCHAR(50), UWC.CreatedAt, 120) as CompletionDate, 
                        CAST(NULL AS INT) as AttemptId,
                        100 as TotalScoreAvailable,
                        W.StartDate as ActualStartTime, 
                        CAST(NULL AS DATETIME) as ActualEndTime, 
                        U.UserCode, 
                        B.BranchName, 
                        W.WaveName, 
                        UW.WaveId as WaveId,
                        COALESCE(UR.RoleName, 'User') as RoleName,
                        CASE WHEN ISNULL(UWC.FileUploaded, 0) = 1 OR (UWC.FileData IS NOT NULL AND DATALENGTH(UWC.FileData) > 0) THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END as CertificateUploaded,
                        UWC.UploadedAt as UploadedAt,
                        UWC.FileName as UploadedFileName,
                        ISNULL(UWC.IsDownloaded, 0) as IsDownloaded,
                        UWC.DownloadedAt as DownloadedAt,
                        ISNULL(UWC.DownloadCount, 0) as DownloadCount
                    FROM DistinctUserWaves UW
                    INNER JOIN AspNetUsers U ON UW.UserId = U.Id
                    INNER JOIN TrainingWaves W ON UW.WaveId = W.Id
                    LEFT JOIN Branches B ON U.BranchId = B.Id
                    LEFT JOIN UserRoles UR ON U.Id = UR.UserId
                    LEFT JOIN DistinctCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = UW.WaveId AND UWC.rn = 1
                    WHERE UW.rn = 1";

                var results = await conn.QueryAsync<Exam.DTOs.ExamResultRowDto>(fallbackSql, new { WaveIds = waveIds });
                
                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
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

                var resultList = results.ToList();

                if (branchId.HasValue && branchId.Value > 0)
                {
                    var selectedBranch = branches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                    if (selectedBranch != null)
                    {
                        resultList = resultList.Where(r => string.Equals(r.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }

                var existingFilesByWave = new Dictionary<int, HashSet<string>>();
                var rootCertFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    if (Directory.Exists(certsBaseDir))
                    {
                        foreach (var file in Directory.EnumerateFiles(certsBaseDir, "*.pdf", SearchOption.TopDirectoryOnly))
                        {
                            rootCertFiles.Add(Path.GetFileNameWithoutExtension(file).Trim());
                        }

                        foreach (var wId in waveIds)
                        {
                            string wDir = Path.Combine(certsBaseDir, wId.ToString());
                            if (Directory.Exists(wDir))
                            {
                                var waveSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                foreach (var file in Directory.EnumerateFiles(wDir, "*.pdf", SearchOption.TopDirectoryOnly))
                                {
                                    waveSet.Add(Path.GetFileNameWithoutExtension(file).Trim());
                                }
                                existingFilesByWave[wId] = waveSet;
                            }
                        }
                    }
                }
                catch { }

                foreach (var row in resultList)
                {
                    if (row.Score > 100m && row.Score <= 1000m)
                    {
                        row.Score = Math.Round(row.Score / 10m, 2);
                    }
                    else if (row.Score > 1000m)
                    {
                        row.Score = Math.Round(row.Score / 100m, 2);
                    }
                    else if (row.Score <= 1.0m && row.Score > 0m)
                    {
                        row.Score = Math.Round(row.Score * 100m, 2);
                    }

                    string uCode = string.IsNullOrWhiteSpace(row.UserCode) ? "0000" : row.UserCode.Trim();
                    int rowWId = row.WaveId ?? (selectedWaveId > 0 ? selectedWaveId : 0);

                    // Verify physical file existence on disk via pre-cached file sets
                    if (!row.CertificateUploaded && !string.IsNullOrWhiteSpace(row.UserCode))
                    {
                        bool fileFound = false;
                        if (existingFilesByWave.TryGetValue(rowWId, out var waveSet) && waveSet.Contains(uCode))
                        {
                            fileFound = true;
                        }
                        else if (rootCertFiles.Contains(uCode))
                        {
                            fileFound = true;
                        }

                        if (fileFound)
                        {
                            row.CertificateUploaded = true;
                            row.UploadedFileName ??= $"{uCode}.pdf";
                            row.UploadedAt ??= DateTime.Now;
                        }
                    }

                    bool hasExistingCert = !string.IsNullOrWhiteSpace(row.CertificateCode) && row.CertificateCode.Trim() != "/";

                    if (row.Score > 75 || hasExistingCert || row.CertificateUploaded)
                    {
                        string wName = row.WaveName ?? "";
                        DateTime wDate = row.ActualStartTime ?? DateTime.Now;
                        string yearStr = wDate.Year.ToString();
                        string waveNumStr = "001";
                        var digits = new string(wName.Where(char.IsDigit).ToArray());
                        if (!string.IsNullOrEmpty(digits))
                        {
                            waveNumStr = digits.PadLeft(3, '0');
                        }
                        else if (rowWId > 0)
                        {
                            waveNumStr = rowWId.ToString().PadLeft(3, '0');
                        }

                        var matchingWave = allWaves.FirstOrDefault(w => w.WaveName == row.WaveName || w.Id == rowWId);
                        string modeStr = matchingWave?.Mode;
                        bool isOnline = matchingWave?.IsOnline ?? (wName.ToLower().Contains("online") || wName.Contains("أونلاين") || wName.Contains("اونلاين"));
                        string modeCode = ExtractModeForSerial(modeStr, isOnline);

                        if (!hasExistingCert)
                        {
                            row.CertificateCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{modeCode}-{uCode}";
                        }

                        row.Status = row.Score > 75 ? "PassedWithCert" : (row.CertificateUploaded ? "CertUploaded" : "PassedWithCert");
                        row.IsPassed = true;
                    }
                    else if (row.Score >= 70 && row.Score <= 75)
                    {
                        row.CertificateCode = null;
                        row.Status = "PassedNoCert";
                        row.IsPassed = true;
                    }
                    else if (row.Score > 0 && row.Score < 70)
                    {
                        row.CertificateCode = null;
                        row.Status = "Failed";
                        row.IsPassed = false;
                    }
                    else
                    {
                        row.CertificateCode = null;
                        row.Status = "NotExamined";
                        row.IsPassed = false;
                    }
                }

                ViewBag.ExamTitle = selectedWaveId == -1 ? "All Waves" : (waves.FirstOrDefault(w => w.Id == selectedWaveId)?.WaveName ?? "No Wave");
                return View(resultList);
            }

            return View(Enumerable.Empty<Exam.DTOs.ExamResultRowDto>());
        }

        [HttpPost]
        public async Task<IActionResult> SendCertificates(int waveId, [FromBody] List<string> selectedIds = null)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                var resultsSql = @"
                    WITH UserRoles AS (
                        SELECT UR.UserId,
                               MAX(CASE WHEN LOWER(R.Name) = 'pharmacist' OR R.Name LIKE N'%صيدل%' THEN 1 ELSE 0 END) as IsPharmacist,
                               MAX(CASE WHEN LOWER(R.Name) = 'assistant' OR R.Name LIKE N'%مساعد%' THEN 1 ELSE 0 END) as IsAssistant,
                               MAX(R.Name) as RoleName
                        FROM AspNetUserRoles UR
                        JOIN AspNetRoles R ON UR.RoleId = R.Id
                        GROUP BY UR.UserId
                    ),
                    DistinctUserWaves AS (
                        SELECT UserId, WaveId,
                               ROW_NUMBER() OVER (PARTITION BY UserId, WaveId ORDER BY Id DESC) as rn
                        FROM dbo.UserWaves
                        WHERE WaveId = @WaveId AND IsActive = 1
                    ),
                    DistinctCertificates AS (
                        SELECT *,
                               ROW_NUMBER() OVER (
                                   PARTITION BY UserId, WaveId 
                                   ORDER BY 
                                       CASE WHEN ISNULL(FileUploaded, 0) = 1 THEN 1 ELSE 2 END,
                                       CASE WHEN CertificateCode IS NOT NULL AND CertificateCode <> '' THEN 1 ELSE 2 END,
                                       ISNULL(Score, 0) DESC,
                                       CreatedAt DESC,
                                       Id DESC
                               ) as rn
                        FROM dbo.UserWaveCertificates
                        WHERE WaveId = @WaveId
                    )
                    SELECT 
                        U.Id, 
                        ISNULL(U.FullName, U.UserName) as StudentName, 
                        U.Email as StudentEmail, 
                        UWC.CertificateCode,
                        UWC.Score,
                        U.UserCode,
                        B.BranchName,
                        W.WaveName,
                        COALESCE(UR.RoleName, 'User') as RoleName,
                        W.StartDate as ActualStartTime
                    FROM DistinctUserWaves UW
                    INNER JOIN AspNetUsers U ON UW.UserId = U.Id
                    INNER JOIN TrainingWaves W ON UW.WaveId = W.Id
                    LEFT JOIN Branches B ON U.BranchId = B.Id
                    LEFT JOIN UserRoles UR ON U.Id = UR.UserId
                    LEFT JOIN DistinctCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = UW.WaveId AND UWC.rn = 1
                    WHERE UW.rn = 1";
                
                var results = (await conn.QueryAsync<dynamic>(resultsSql, new { WaveId = waveId })).ToList();

                if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
                {
                    var currentUser = await _userManager.GetUserAsync(User);
                    if (currentUser != null && currentUser.BranchId.HasValue)
                    {
                        var branchName = await conn.QueryFirstOrDefaultAsync<string>(
                            "SELECT BranchName FROM Branches WHERE Id = @Id", 
                            new { Id = currentUser.BranchId.Value });
                            
                        if (!string.IsNullOrEmpty(branchName))
                        {
                            results = results.Where(r => string.Equals((string)r.BranchName, branchName, StringComparison.OrdinalIgnoreCase)).ToList();
                        }
                        else
                        {
                            results = new List<dynamic>();
                        }
                    }
                    else
                    {
                        results = new List<dynamic>();
                    }
                }

                if (selectedIds != null && selectedIds.Any())
                {
                    results = results.Where(r => selectedIds.Contains((string)r.Id)).ToList();
                }

                var trainees = results.ToList();
                if (!trainees.Any()) return Json(new { success = false, message = "لم يتم اختيار موظفين لإرسال الشهادات لهم." });

                int count = 0;

                string templatePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "images", "certificate_template.png");

                if (!System.IO.File.Exists(templatePath))
                    return Json(new { success = false, message = "لم يتم العثور على تصميم الشهادة الافتراضي." });

                string courseType = "PB";

                foreach (var student in trainees)
                {
                    string code = student.CertificateCode;
                    if (string.IsNullOrEmpty(code))
                    {
                        string waveNum = "001";
                        var digits = new string(((string)(student.WaveName ?? "")).Where(char.IsDigit).ToArray());
                        if (!string.IsNullOrEmpty(digits)) waveNum = digits.PadLeft(3, '0');
                        
                        DateTime waveDate = student.ActualStartTime ?? DateTime.Now;
                        string yearStr = waveDate.Year.ToString();
                        string userCodeStr = student.UserCode ?? "0000";
                        
                        string roleAbbr = "PH";
                        string roleName = student.RoleName;
                        if (roleName != null && (roleName.ToLower().Contains("assistant") || roleName.Contains("مساعد")))
                        {
                            roleAbbr = "AS";
                        }
                        
                        code = $"WTTA-{yearStr}-{waveNum}-{courseType}-{roleAbbr}-{userCodeStr}";
                        
                        if (!string.IsNullOrEmpty((string)student.Id))
                        {
                            var certExists = await conn.QueryFirstOrDefaultAsync<int?>(
                                "SELECT Id FROM dbo.UserWaveCertificates WHERE UserId = @UserId AND WaveId = @WaveId",
                                new { UserId = (string)student.Id, WaveId = waveId });

                            if (certExists != null)
                            {
                                await conn.ExecuteAsync(@"
                                    UPDATE dbo.UserWaveCertificates 
                                    SET CertificateCode = @CertCode
                                    WHERE UserId = @UserId AND WaveId = @WaveId",
                                    new { CertCode = code, UserId = (string)student.Id, WaveId = waveId });
                            }
                            else
                            {
                                await conn.ExecuteAsync(@"
                                    INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, Score, CreatedAt)
                                    VALUES (@UserId, @WaveId, @CertCode, NULL, @CreatedAt)",
                                    new { UserId = (string)student.Id, WaveId = waveId, CertCode = code, CreatedAt = DateTime.Now });
                            }
                        }
                    }

                    using var ms = new MemoryStream();
                    using (var document = new PdfSharpCore.Pdf.PdfDocument())
                    {
                        var page = document.AddPage();
                        page.Orientation = PdfSharpCore.PageOrientation.Landscape;
                        using (var gfx = PdfSharpCore.Drawing.XGraphics.FromPdfPage(page))
                        {
                            using (var image = PdfSharpCore.Drawing.XImage.FromFile(templatePath))
                            {
                                page.Width = image.PointWidth;
                                page.Height = image.PointHeight;
                                gfx.DrawImage(image, 0, 0, page.Width, page.Height);
                            }

                            var font = new PdfSharpCore.Drawing.XFont("Great Vibes", 72, PdfSharpCore.Drawing.XFontStyle.Regular);
                            gfx.DrawString((string)student.StudentName, font, PdfSharpCore.Drawing.XBrushes.Navy,
                                new PdfSharpCore.Drawing.XRect(0, page.Height * 0.40, page.Width, 120),
                                PdfSharpCore.Drawing.XStringFormats.Center);

                            var codeFont = new PdfSharpCore.Drawing.XFont("Arial", 12, PdfSharpCore.Drawing.XFontStyle.Bold);
                            gfx.DrawString($"Verification ID: {code}", codeFont, PdfSharpCore.Drawing.XBrushes.DimGray, 
                                new PdfSharpCore.Drawing.XRect(60, page.Height - 100, page.Width - 120, 40), 
                                PdfSharpCore.Drawing.XStringFormats.BottomLeft);
                        }
                        document.Save(ms, false);
                    }

                    byte[] pdfBytes = ms.ToArray();
                    string waveName = student.WaveName ?? "";
                    string subject = $"تهانينا! شهادة إتمام الدورة التدريبية {waveName}";
                    string htmlBody = $@"
                    <div dir='rtl' style='font-family: Arial, sans-serif; padding: 20px; color: #333;'>
                        <p>عزيزي <strong>{student.StudentName}</strong>،</p>
                        <p>تهانينا الحارة! لقد حصلت على شهادة إتمام الدورة التدريبية لـ <strong>{waveName}</strong> بنجاح وتفوق.</p>
                        <p>مرفق مع هذه الرسالة شهادة التخرج الخاصة بك كملف PDF.</p>
                        <p>كود الشهادة المرجعي الخاص بك هو: <strong>{code}</strong></p>
                        <br>
                        <p>مع خالص تمنياتنا بدوام النجاح والتوفيق،</p>
                        <p>Walid Tarshoubi Training Academy</p>
                    </div>
                ";

                    await _emailSender.SendEmailWithAttachmentAsync((string)student.StudentEmail, subject, htmlBody, pdfBytes, $"Certificate_{((string)student.StudentName).Replace(" ", "_")}.pdf");
                    
                    count++;
                }
                return Json(new { success = true, message = $"تم إرسال {count} شهادة بنجاح!" });
            }
            catch (System.Exception ex)
            {
                return Json(new { success = false, message = "خطأ في السيرفر: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UploadCertificateTemplate(int examId, IFormFile templateFile)
        {
            if (templateFile == null || templateFile.Length == 0) return BadRequest("No file uploaded");

            var fileName = $"cert_template_{examId}_{Guid.NewGuid().ToString("N").Substring(0, 6)}{Path.GetExtension(templateFile.FileName)}";
            var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "certs", fileName);

            Directory.CreateDirectory(Path.GetDirectoryName(filePath));

            using (var stream = new FileStream(filePath, FileMode.Create))
            {
                await templateFile.CopyToAsync(stream);
            }

            var relativePath = $"/uploads/certs/{fileName}";
            using (var conn = new SqlConnection(_connectionString))
            {
                await conn.ExecuteAsync("UPDATE Exams SET CertificateTemplatePath = @Path WHERE Id = @Id", new { Path = relativePath, Id = examId });
            }

            return Json(new { success = true, path = relativePath });
        }

        [HttpPost]
        public async Task<IActionResult> UploadCertificatesOnlyExcel(IFormFile excelFile, int? examId = null, int? waveId = null)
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
                    if (headers.ContainsKey("Code") || headers.ContainsKey("UserCode") || headers.ContainsKey("User Code") || 
                        headers.ContainsKey("الرمز") || headers.ContainsKey("الكود") || headers.ContainsKey("كود") || 
                        headers.ContainsKey("Certificate") || headers.ContainsKey("CertificateCode") || headers.ContainsKey("الشهادة") || 
                        headers.ContainsKey("كود الشهادة"))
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

                var colUserCode = GetCol("UserCode", "User Code", "Code", "الكود", "كود", "كود الطالب", "كود المستخدم");
                var colCertificateCode = GetCol("CertificateCode", "Certificate Code", "Certificate", "الشهادة", "كود الشهادة", "رقم الشهادة");
                var colScore = GetCol("Score", "الدرجة", "النسبة", "النسبه", "النسبة المئوية", "الدرجة المئوية", "درجة", "نسبة", "نسبه", "Score %", "Percentage", "النتيجة", "النتيجه", "الدرجة النهائية", "الدرجة النهائيه", "درجة الاختبار", "درجة الإختبار", "Grade", "Mark");
                var colWaveName = GetCol("WaveName", "Wave Name", "Wave", "الويف", "الدورة", "المجموعة");
                var colStudentName = GetCol("FullName", "StudentName", "Student Name", "Name", "UserName", "الاسم", "اسم الطالب", "الاسم بالكامل", "الاسم ثلاثي");
                var colEmail = GetCol("Email", "Mail", "الايميل", "البريد الالكتروني", "البريد الإلكتروني", "الميل");
                var colBranchName = GetCol("BranchName", "Branch Name", "Branch", "الفرع", "فرع", "الفرع/المنطقة");
                var colRole = GetCol("RoleName", "Role", "الدور", "الوظيفة", "الوظيفه");

                if (colUserCode == null)
                {
                    return Json(new { 
                        success = false, 
                        message = "الملف المرفوع يجب أن يحتوي على عمود كود المستخدم (UserCode) على الأقل." 
                    });
                }

                var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? headerRow;
                int updatedCount = 0;
                var skippedCodes = new List<string>();

                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var branchList = (await _examService.GetAllBranchesAsync())
                    .Select(b => (
                        Id: int.TryParse(b.Id, out var bid) ? bid : 0,
                        Name: (b.BranchName ?? "").Trim(),
                        Code: (b.BranchCode ?? "").Trim()))
                    .Where(b => b.Id > 0 && (!string.IsNullOrEmpty(b.Name) || !string.IsNullOrEmpty(b.Code)))
                    .ToList();

                for (int row = headerRow + 1; row <= lastRow; row++)
                {
                    var rawUserCode = worksheet.Cell(row, colUserCode.Value).Value.ToString()?.Trim();
                    var rawCertCode = colCertificateCode != null ? worksheet.Cell(row, colCertificateCode.Value).Value.ToString()?.Trim() : null;
                    var rawWaveName = colWaveName != null ? worksheet.Cell(row, colWaveName.Value).Value.ToString()?.Trim() : null;
                    var rawScore = colScore != null ? worksheet.Cell(row, colScore.Value).Value.ToString()?.Trim() : null;
                    var rawStudentName = colStudentName != null ? worksheet.Cell(row, colStudentName.Value).Value.ToString()?.Trim() : null;
                    var rawEmail = colEmail != null ? worksheet.Cell(row, colEmail.Value).Value.ToString()?.Trim() : null;
                    var rawBranchName = colBranchName != null ? worksheet.Cell(row, colBranchName.Value).Value.ToString()?.Trim() : null;
                    var rawRole = colRole != null ? worksheet.Cell(row, colRole.Value).Value.ToString()?.Trim() : null;

                    if (string.IsNullOrWhiteSpace(rawUserCode) && string.IsNullOrWhiteSpace(rawEmail)) continue;

                    if (!string.IsNullOrWhiteSpace(rawUserCode) && double.TryParse(rawUserCode, out var codeDouble))
                    {
                        rawUserCode = ((long)codeDouble).ToString();
                    }

                    decimal? parsedScore = null;
                    if (colScore != null)
                    {
                        var scoreCell = worksheet.Cell(row, colScore.Value);
                        if (!scoreCell.IsEmpty())
                        {
                            try
                            {
                                if (scoreCell.DataType == ClosedXML.Excel.XLDataType.Number)
                                {
                                    decimal dVal = (decimal)scoreCell.GetDouble();
                                    if (dVal > 100m && dVal <= 1000m)
                                    {
                                        dVal = dVal / 10m;
                                    }
                                    else if (dVal > 1000m)
                                    {
                                        dVal = dVal / 100m;
                                    }
                                    else if (dVal <= 1.0m && dVal > 0m)
                                    {
                                        dVal = dVal * 100m;
                                    }
                                    parsedScore = Math.Round(dVal, 2);
                                }
                            }
                            catch { }

                            if (!parsedScore.HasValue && !string.IsNullOrWhiteSpace(rawScore))
                            {
                                var cleanScoreStr = rawScore.Replace("%", "").Trim();
                                if (decimal.TryParse(cleanScoreStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var sVal) ||
                                    decimal.TryParse(cleanScoreStr, out sVal))
                                {
                                    if (sVal > 100m && sVal <= 1000m)
                                    {
                                        sVal = sVal / 10m;
                                    }
                                    else if (sVal > 1000m)
                                    {
                                        sVal = sVal / 100m;
                                    }
                                    else if (sVal <= 1.0m && sVal > 0m && cleanScoreStr != "1" && cleanScoreStr != "1.0")
                                    {
                                        sVal = sVal * 100m;
                                    }
                                    parsedScore = Math.Round(sVal, 2);
                                }
                            }
                        }
                    }

                    ApplicationUser user = null;
                    if (!string.IsNullOrWhiteSpace(rawUserCode))
                    {
                        var existingId = await conn.QueryFirstOrDefaultAsync<string>(@"
                            SELECT TOP 1 Id 
                            FROM AspNetUsers 
                            WHERE LTRIM(RTRIM(UserCode)) = @Code 
                               OR (TRY_CAST(UserCode AS BIGINT) = TRY_CAST(@Code AS BIGINT) AND @Code NOT LIKE '%[^0-9]%')",
                            new { Code = rawUserCode });

                        if (!string.IsNullOrEmpty(existingId))
                        {
                            user = await _userManager.FindByIdAsync(existingId);
                        }
                    }
                    if (user == null && !string.IsNullOrWhiteSpace(rawEmail))
                    {
                        user = await _userManager.FindByEmailAsync(rawEmail.Trim());
                    }

                    if (user == null)
                    {
                        if (string.IsNullOrWhiteSpace(rawEmail))
                        {
                            rawEmail = $"{rawUserCode}@eltarshouby.com";
                        }
                        
                        var displayName = rawStudentName;
                        if (string.IsNullOrWhiteSpace(displayName))
                        {
                            displayName = $"Trainee {rawUserCode}";
                        }

                        int? resolvedBranchId = null;
                        if (!string.IsNullOrWhiteSpace(rawBranchName))
                        {
                            resolvedBranchId = BranchNameResolver.ResolveBranchId(rawBranchName, branchList);
                        }
                        else
                        {
                            // Auto-lookup branch from HR Employees
                            var hrLocation = await conn.QueryFirstOrDefaultAsync<string>(@"
                                SELECT TOP 1 E.LocationCode 
                                FROM [HR].dbo.Employees E 
                                WHERE (E.[No.] = @Code OR (TRY_CAST(E.[No.] as bigint) = TRY_CAST(@Code as bigint) AND @Code IS NOT NULL))
                                   OR REPLACE(E.SearchName, ' ', '') = REPLACE(@Name, ' ', '')",
                                new { Code = rawUserCode, Name = displayName });

                            if (!string.IsNullOrWhiteSpace(hrLocation))
                            {
                                resolvedBranchId = BranchNameResolver.ResolveBranchId(hrLocation.Trim(), branchList);
                            }
                        }

                        var newUser = new ApplicationUser
                        {
                            UserName = rawEmail,
                            Email = rawEmail,
                            FullName = displayName,
                            UserCode = rawUserCode,
                            BranchId = resolvedBranchId,
                            IsActive = true,
                        };

                        var createResult = await _userManager.CreateAsync(newUser, "Test@2468");
                        if (createResult.Succeeded)
                        {
                            string resolvedRole = "Pharmacist";
                            if (!string.IsNullOrWhiteSpace(rawRole))
                            {
                                var lowerRole = rawRole.ToLower();
                                if (lowerRole.Contains("pharmacist") || lowerRole.Contains("صيدل") || lowerRole.Contains("doctor"))
                                {
                                    resolvedRole = "Pharmacist";
                                }
                                else if (lowerRole.Contains("assistant") || lowerRole.Contains("مساعد"))
                                {
                                    resolvedRole = "Assistant";
                                }
                                else if (lowerRole.Contains("admin"))
                                {
                                    resolvedRole = "Admin";
                                }
                                else if (lowerRole.Contains("hr"))
                                {
                                    resolvedRole = "HR";
                                }
                            }
                            await _userManager.AddToRoleAsync(newUser, resolvedRole);
                            user = newUser;
                        }
                        else
                        {
                            var errors = string.Join(", ", createResult.Errors.Select(e => e.Description));
                            skippedCodes.Add($"{rawUserCode} (فشل الإنشاء: {errors})");
                            continue;
                        }
                    }
                    else
                    {
                        bool needsUpdate = false;
                        if (!string.IsNullOrWhiteSpace(rawStudentName) && user.FullName != rawStudentName)
                        {
                            user.FullName = rawStudentName;
                            needsUpdate = true;
                        }
                        if (!string.IsNullOrWhiteSpace(rawBranchName))
                        {
                            var dbBranchId = BranchNameResolver.ResolveBranchId(rawBranchName, branchList);
                            if (dbBranchId.HasValue && user.BranchId != dbBranchId.Value)
                            {
                                user.BranchId = dbBranchId.Value;
                                needsUpdate = true;
                            }
                        }
                        else if (!user.BranchId.HasValue)
                        {
                            // Auto-lookup branch from HR Employees if currently null
                            var hrLocation = await conn.QueryFirstOrDefaultAsync<string>(@"
                                SELECT TOP 1 E.LocationCode 
                                FROM [HR].dbo.Employees E 
                                WHERE (E.[No.] = @Code OR (TRY_CAST(E.[No.] as bigint) = TRY_CAST(@Code as bigint) AND @Code IS NOT NULL))
                                   OR REPLACE(E.SearchName, ' ', '') = REPLACE(@Name, ' ', '')",
                                new { Code = user.UserCode, Name = user.FullName });

                            if (!string.IsNullOrWhiteSpace(hrLocation))
                            {
                                var dbBranchId = BranchNameResolver.ResolveBranchId(hrLocation.Trim(), branchList);
                                if (dbBranchId.HasValue && user.BranchId != dbBranchId.Value)
                                {
                                    user.BranchId = dbBranchId.Value;
                                    needsUpdate = true;
                                }
                            }
                        }

                        if (needsUpdate)
                        {
                            await _userManager.UpdateAsync(user);
                        }
                    }

                    if (user != null)
                    {
                        int resolvedWaveId = 0;
                        if (!string.IsNullOrWhiteSpace(rawWaveName))
                        {
                            var dbWaveId = await conn.QueryFirstOrDefaultAsync<int?>(
                                "SELECT Id FROM dbo.TrainingWaves WHERE WaveName = @WaveName",
                                new { WaveName = rawWaveName });

                            if (dbWaveId == null)
                            {
                                dbWaveId = await conn.QueryFirstOrDefaultAsync<int>(@"
                                    INSERT INTO dbo.TrainingWaves (WaveName, StartDate) 
                                    VALUES (@WaveName, @StartDate);
                                    SELECT CAST(SCOPE_IDENTITY() as int);",
                                    new { WaveName = rawWaveName, StartDate = DateTime.Now });
                            }
                            resolvedWaveId = dbWaveId ?? 0;
                        }

                        if (resolvedWaveId <= 0)
                        {
                            resolvedWaveId = waveId ?? 0;
                        }

                        if (resolvedWaveId <= 0 && examId.HasValue && examId.Value > 0)
                        {
                            resolvedWaveId = await conn.QueryFirstOrDefaultAsync<int>(
                                "SELECT WaveId FROM Exams WHERE Id = @ExamId",
                                new { ExamId = examId.Value });
                        }

                        if (resolvedWaveId <= 0)
                        {
                            resolvedWaveId = await conn.QueryFirstOrDefaultAsync<int>(
                                "SELECT TOP 1 Id FROM TrainingWaves ORDER BY StartDate DESC");
                        }

                        if (resolvedWaveId > 0)
                        {
                            var userWaveExists = await conn.QueryFirstOrDefaultAsync<int?>(
                                "SELECT WaveId FROM dbo.UserWaves WHERE UserId = @UserId AND WaveId = @WaveId",
                                new { UserId = user.Id, WaveId = resolvedWaveId });

                            if (userWaveExists == null)
                            {
                                await conn.ExecuteAsync(@"
                                    INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive)
                                    VALUES (@UserId, @WaveId, @JoinDate, 1)",
                                    new { UserId = user.Id, WaveId = resolvedWaveId, JoinDate = DateTime.Now });
                            }
                            else
                            {
                                await conn.ExecuteAsync(@"
                                    UPDATE dbo.UserWaves 
                                    SET IsActive = 1 
                                    WHERE UserId = @UserId AND WaveId = @WaveId",
                                    new { UserId = user.Id, WaveId = resolvedWaveId });
                            }

                            var certExists = await conn.QueryFirstOrDefaultAsync<int?>(
                                "SELECT Id FROM dbo.UserWaveCertificates WHERE UserId = @UserId AND WaveId = @WaveId",
                                new { UserId = user.Id, WaveId = resolvedWaveId });

                            string finalCertCode = rawCertCode;
                            if (string.IsNullOrWhiteSpace(finalCertCode))
                            {
                                if (parsedScore.HasValue && parsedScore.Value > 75m)
                                {
                                    var waveInfo = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                                        SELECT WaveName, StartDate, ISNULL(IsOnline, 0) AS IsOnline, Mode 
                                        FROM TrainingWaves 
                                        WHERE Id = @WaveId", new { WaveId = resolvedWaveId });

                                    if (waveInfo != null)
                                    {
                                        string wName = (string)waveInfo.WaveName ?? "";
                                        DateTime wDate = waveInfo.StartDate ?? DateTime.Now;
                                        string yearStr = wDate.Year.ToString();
                                        string waveNumStr = "001";
                                        var digits = new string(wName.Where(char.IsDigit).ToArray());
                                        if (!string.IsNullOrEmpty(digits))
                                        {
                                            waveNumStr = digits.PadLeft(3, '0');
                                        }
                                        else
                                        {
                                            waveNumStr = resolvedWaveId.ToString().PadLeft(3, '0');
                                        }

                                        bool isWOnline = waveInfo.IsOnline != null && Convert.ToBoolean(waveInfo.IsOnline);
                                        string wModeProp = waveInfo.Mode != null ? (string)waveInfo.Mode : null;
                                        string mCode = ExtractModeForSerial(wModeProp, isWOnline || wName.ToLower().Contains("online") || wName.Contains("أونلاين"));
                                        string uCode = string.IsNullOrWhiteSpace(user.UserCode) ? "0000" : user.UserCode.Trim();
                                        finalCertCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{mCode}-{uCode}";
                                    }
                                }
                                else
                                {
                                    finalCertCode = null;
                                }
                            }

                            if (certExists != null)
                            {
                                await conn.ExecuteAsync(@"
                                    UPDATE dbo.UserWaveCertificates 
                                    SET CertificateCode = COALESCE(@CertCode, CertificateCode), 
                                        Score = COALESCE(@Score, Score)
                                    WHERE UserId = @UserId AND WaveId = @WaveId",
                                    new { CertCode = finalCertCode, Score = parsedScore, UserId = user.Id, WaveId = resolvedWaveId });
                            }
                            else
                            {
                                await conn.ExecuteAsync(@"
                                    INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, Score, CreatedAt)
                                    VALUES (@UserId, @WaveId, @CertCode, @Score, @CreatedAt)",
                                    new { UserId = user.Id, WaveId = resolvedWaveId, CertCode = finalCertCode, Score = parsedScore, CreatedAt = DateTime.Now });
                            }
                        }

                        updatedCount++;
                    }
                }

                var msg = $"تم معالجة وتحديث البيانات بنجاح لعدد {updatedCount} مستخدم.";
                if (skippedCodes.Any())
                {
                    msg += $" تم مواجهة مشكلات/تخطي لبعض الأكواد: {string.Join(", ", skippedCodes.Take(10))}";
                    if (skippedCodes.Count > 10) msg += $" (وآخرين...)";
                }

                return Json(new { success = true, message = msg });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء قراءة الملف: " + ex.Message });
            }
        }

        [HttpPost]
        [RequestSizeLimit(524288000)] // 500 MB
        [RequestFormLimits(MultipartBodyLengthLimit = 524288000)]
        public async Task<IActionResult> UploadCertificatesPdfs(List<IFormFile> pdfFiles, int? waveId = null)
        {
            if (pdfFiles == null || !pdfFiles.Any())
            {
                return Json(new { success = false, message = "يرجى اختيار ملفات PDF للرفع." });
            }

            if (!waveId.HasValue || waveId.Value <= 0)
            {
                return Json(new { success = false, message = "يرجى تحديد الـ Wave أولاً قبل رفع الشهادات." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await EnsureCertificateTrackingColumnsAsync(conn);

                var waveInfo = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT Id, WaveName, StartDate, ISNULL(IsOnline, 0) AS IsOnline, Mode
                    FROM TrainingWaves 
                    WHERE Id = @WaveId", new { WaveId = waveId.Value });

                if (waveInfo == null)
                {
                    return Json(new { success = false, message = "الـ Wave المحدد غير موجود بالنظام." });
                }

                string waveName = (string)waveInfo.WaveName ?? "";
                DateTime waveDate = waveInfo.StartDate ?? DateTime.Now;
                string yearStr = waveDate.Year.ToString();

                string waveNumStr = "001";
                var digits = new string(waveName.Where(char.IsDigit).ToArray());
                if (!string.IsNullOrEmpty(digits))
                {
                    waveNumStr = digits.PadLeft(3, '0');
                }
                else
                {
                    waveNumStr = waveId.Value.ToString().PadLeft(3, '0');
                }

                bool isWaveOnline = waveInfo.IsOnline != null && Convert.ToBoolean(waveInfo.IsOnline);
                string waveModeProp = waveInfo.Mode != null ? (string)waveInfo.Mode : null;
                string modeCode = ExtractModeForSerial(waveModeProp, isWaveOnline || waveName.ToLower().Contains("online") || waveName.Contains("أونلاين") || waveName.Contains("اونلاين"));

                string webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                string waveUploadDir = Path.Combine(webRoot, "uploads", "certificates", waveId.Value.ToString());
                if (!Directory.Exists(waveUploadDir))
                {
                    Directory.CreateDirectory(waveUploadDir);
                }

                int successCount = 0;
                int emailSentCount = 0;
                var skippedCodes = new List<string>();

                foreach (var pdf in pdfFiles)
                {
                    if (pdf == null || pdf.Length == 0) continue;

                    string rawFileName = Path.GetFileNameWithoutExtension(pdf.FileName).Trim();
                    string fileName = rawFileName;
                    if (!double.TryParse(fileName, out var codeDouble) && !long.TryParse(fileName, out _))
                    {
                        var codeMatch = System.Text.RegularExpressions.Regex.Match(fileName, @"\d+");
                        if (codeMatch.Success)
                        {
                            fileName = codeMatch.Value;
                        }
                    }
                    else if (double.TryParse(fileName, out codeDouble))
                    {
                        fileName = ((long)codeDouble).ToString();
                    }

                    var student = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT TOP 1 U.Id, ISNULL(U.FullName, U.UserName) as StudentName, U.Email, U.UserCode, UWC.CertificateCode
                        FROM AspNetUsers U
                        LEFT JOIN dbo.UserWaveCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = @WaveId
                        WHERE LTRIM(RTRIM(U.UserCode)) = @RawCode
                           OR LTRIM(RTRIM(U.UserCode)) = @UserCode
                           OR (TRY_CAST(LTRIM(RTRIM(U.UserCode)) AS BIGINT) = TRY_CAST(@UserCode AS BIGINT) AND @UserCode NOT LIKE '%[^0-9]%')",
                        new { RawCode = rawFileName, UserCode = fileName, WaveId = waveId.Value });

                    if (student == null)
                    {
                        student = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                            SELECT TOP 1 U.Id, ISNULL(U.FullName, U.UserName) as StudentName, U.Email, U.UserCode, UWC.CertificateCode
                            FROM AspNetUsers U
                            LEFT JOIN dbo.UserWaveCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = @WaveId
                            WHERE U.UserName = @UserCode OR U.UserName = @RawCode OR U.Email LIKE @EmailPattern",
                            new { RawCode = rawFileName, UserCode = fileName, EmailPattern = $"{fileName}@%", WaveId = waveId.Value });
                    }

                    if (student == null)
                    {
                        skippedCodes.Add(rawFileName);
                        continue;
                    }

                    string studentId = (string)student.Id;
                    string studentUserCode = !string.IsNullOrWhiteSpace((string)student.UserCode)
                        ? ((string)student.UserCode).Trim()
                        : fileName;
                    string certCode = (string)student.CertificateCode;

                    if (string.IsNullOrWhiteSpace(certCode))
                    {
                        certCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{modeCode}-{studentUserCode}";
                    }

                    using var ms = new MemoryStream();
                    await pdf.CopyToAsync(ms);
                    byte[] pdfBytes = ms.ToArray();

                    string savedFileName = $"{studentUserCode}.pdf";
                    string targetPath = Path.Combine(waveUploadDir, savedFileName);
                    await System.IO.File.WriteAllBytesAsync(targetPath, pdfBytes);

                    bool verifiedOnServer = System.IO.File.Exists(targetPath) && new FileInfo(targetPath).Length > 0;
                    if (!verifiedOnServer)
                    {
                        skippedCodes.Add($"{studentUserCode} (تعذر حفظ الملف على السيرفر)");
                        continue;
                    }

                    var userWaveExists = await conn.QueryFirstOrDefaultAsync<int?>(
                        "SELECT 1 FROM dbo.UserWaves WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { UserId = studentId, WaveId = waveId.Value });

                    if (userWaveExists == null)
                    {
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive)
                            VALUES (@UserId, @WaveId, GETDATE(), 1)",
                            new { UserId = studentId, WaveId = waveId.Value });
                    }
                    else
                    {
                        await conn.ExecuteAsync(@"
                            UPDATE dbo.UserWaves
                            SET IsActive = 1
                            WHERE UserId = @UserId AND WaveId = @WaveId",
                            new { UserId = studentId, WaveId = waveId.Value });
                    }

                    var certExists = await conn.QueryFirstOrDefaultAsync<int?>(
                        "SELECT Id FROM dbo.UserWaveCertificates WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { UserId = studentId, WaveId = waveId.Value });

                    if (certExists != null)
                    {
                        await conn.ExecuteAsync(@"
                            UPDATE dbo.UserWaveCertificates 
                            SET CertificateCode = @CertCode,
                                FileUploaded = 1,
                                UploadedAt = GETDATE(),
                                FileName = @FileName,
                                FileData = @FileData,
                                CreatedAt = ISNULL(CreatedAt, GETDATE())
                            WHERE UserId = @UserId AND WaveId = @WaveId",
                            new { CertCode = certCode, FileName = savedFileName, FileData = pdfBytes, UserId = studentId, WaveId = waveId.Value });
                    }
                    else
                    {
                        await conn.ExecuteAsync(@"
                            INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, EmailSent, Score, CreatedAt, FileUploaded, UploadedAt, FileName, FileData, IsDownloaded, DownloadCount)
                            VALUES (@UserId, @WaveId, @CertCode, 0, NULL, GETDATE(), 1, GETDATE(), @FileName, @FileData, 0, 0)",
                            new { UserId = studentId, WaveId = waveId.Value, CertCode = certCode, FileName = savedFileName, FileData = pdfBytes });
                    }

                    successCount++;
                }

                string msg = $"تم رفع الشهادات والتأكد من وجودها على السيرفر وتوليد الأكواد بنجاح لعدد {successCount} متدرب (متاحة الآن للتحميل من بروفايل كل متدرب).";
                if (skippedCodes.Any())
                {
                    msg += $" تعذر العثور على المستخدمين للأكواد التالية: {string.Join(", ", skippedCodes.Take(10))}";
                    if (skippedCodes.Count > 10) msg += " (وآخرين...)";
                }

                return Json(new { 
                    success = true, 
                    message = msg,
                    successCount = successCount,
                    emailSentCount = emailSentCount,
                    skippedCount = skippedCodes.Count,
                    skippedCodes = skippedCodes
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء معالجة ملفات الشهادات: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> ResendCertificateEmail(string userId, int waveId, IFormFile? pdfFile)
        {
            if (string.IsNullOrEmpty(userId) || waveId <= 0)
            {
                return Json(new { success = false, message = "بيانات غير صالحة." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await EnsureCertificateTrackingColumnsAsync(conn);

                var user = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT U.Id, ISNULL(U.FullName, U.UserName) as StudentName, U.Email, U.UserCode, UWC.CertificateCode, UWC.FileData, W.WaveName, W.StartDate, ISNULL(W.IsOnline, 0) AS IsOnline, W.Mode
                    FROM AspNetUsers U
                    LEFT JOIN dbo.UserWaveCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = @WaveId
                    JOIN TrainingWaves W ON W.Id = @WaveId
                    WHERE U.Id = @UserId", new { UserId = userId, WaveId = waveId });

                if (user == null)
                {
                    return Json(new { success = false, message = "لم يتم العثور على بيانات المستخدم أو الـ Wave." });
                }

                string userEmail = user.Email;
                if (string.IsNullOrWhiteSpace(userEmail))
                {
                    return Json(new { success = false, message = "هذا المستخدم ليس لديه بريد إلكتروني مسجل." });
                }

                string userCodeStr = ((string)user.UserCode ?? "").Trim();
                string certCode = (string)user.CertificateCode;
                string waveName = (string)user.WaveName ?? "";

                if (string.IsNullOrWhiteSpace(certCode))
                {
                    string waveNumStr = "001";
                    var digits = new string(waveName.Where(char.IsDigit).ToArray());
                    if (!string.IsNullOrEmpty(digits))
                    {
                        waveNumStr = digits.PadLeft(3, '0');
                    }
                    else
                    {
                        waveNumStr = waveId.ToString().PadLeft(3, '0');
                    }

                    DateTime waveDate = user.StartDate ?? DateTime.Now;
                    string yearStr = waveDate.Year.ToString();
                    bool isWaveOnline = user.IsOnline != null && Convert.ToBoolean(user.IsOnline);
                    string userModeProp = user.Mode != null ? (string)user.Mode : null;
                    string modeCode = ExtractModeForSerial(userModeProp, isWaveOnline || waveName.ToLower().Contains("online") || waveName.Contains("أونلاين") || waveName.Contains("اونلاين"));

                    certCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{modeCode}-{userCodeStr}";
                }

                string webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                string waveUploadDir = Path.Combine(webRoot, "uploads", "certificates", waveId.ToString());
                if (!Directory.Exists(waveUploadDir))
                {
                    Directory.CreateDirectory(waveUploadDir);
                }

                string savedFileName = $"{userCodeStr}.pdf";
                string filePath = Path.Combine(waveUploadDir, savedFileName);
                byte[]? pdfBytes = null;

                if (pdfFile != null && pdfFile.Length > 0)
                {
                    using var ms = new MemoryStream();
                    await pdfFile.CopyToAsync(ms);
                    pdfBytes = ms.ToArray();
                    await System.IO.File.WriteAllBytesAsync(filePath, pdfBytes);
                }
                else if (System.IO.File.Exists(filePath))
                {
                    pdfBytes = await System.IO.File.ReadAllBytesAsync(filePath);
                }
                else if (user.FileData != null)
                {
                    pdfBytes = (byte[])user.FileData;
                    if (pdfBytes != null && pdfBytes.Length > 0)
                    {
                        await System.IO.File.WriteAllBytesAsync(filePath, pdfBytes);
                    }
                }

                if (pdfBytes == null || pdfBytes.Length == 0)
                {
                    return Json(new { success = false, message = $"ملف الـ PDF غير موجود للمستخدم ({userCodeStr}). يرجى رفع ملف PDF لهذا الطالب أولاً أو اختياره من نافذة الإرسال." });
                }

                string emailSubject = $"شهادة التخرج الرسمية - أكاديمية الطرشوبي ({waveName})";
                string emailBody = $@"
                    <div dir='rtl' style='font-family: Arial, sans-serif; padding: 25px; color: #1e293b; background-color: #f8fafc; border-radius: 16px;'>
                        <div style='max-width: 600px; margin: 0 auto; background: #ffffff; padding: 30px; border-radius: 20px; box-shadow: 0 4px 6px -1px rgba(0, 0, 0, 0.1); border: 1px solid #e2e8f0;'>
                            <h2 style='color: #059669; font-size: 22px; margin-bottom: 15px;'>تهانينا لك! 🎓</h2>
                            <p style='font-size: 15px; line-height: 1.6;'>عزيزي/عزيزتي <strong>{user.StudentName}</strong>،</p>
                            <p style='font-size: 14px; line-height: 1.6; color: #475569;'>نحيطكم علماً بأنه قد تم إرسال شهادة التخرج الرسمية الخاصة بكم لدورة <strong>{waveName}</strong> بنجاح. تجدون نسخة الشهادة بصيغة (PDF) مرفقة مع هذا البريد.</p>
                            
                            <div style='margin: 20px 0; padding: 15px; background: #ecfdf5; border: 1px border #a7f3d0; border-radius: 12px;'>
                                <p style='margin: 0; font-size: 12px; color: #047857; font-weight: bold;'>كود الشهادة التسلسلي (Serial Code):</p>
                                <p style='margin: 5px 0 0 0; font-family: monospace; font-size: 16px; font-weight: bold; color: #065f46; letter-spacing: 1px;'>{certCode}</p>
                            </div>

                            <p style='font-size: 13px; color: #64748b; margin-top: 25px;'>مع أطيب التمنيات لكم بدوام التوفيق والنجاح،<br/><strong>أكاديمية الطرشوبي</strong></p>
                        </div>
                    </div>";

                await _emailSender.SendEmailWithAttachmentAsync(userEmail, emailSubject, emailBody, pdfBytes, $"{userCodeStr}_Certificate.pdf");

                var uwExists = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT 1 FROM dbo.UserWaves WHERE UserId = @UserId AND WaveId = @WaveId",
                    new { UserId = userId, WaveId = waveId });

                if (uwExists == null)
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.UserWaves (UserId, WaveId, JoinDate, IsActive)
                        VALUES (@UserId, @WaveId, GETDATE(), 1)",
                        new { UserId = userId, WaveId = waveId });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaves SET IsActive = 1 WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { UserId = userId, WaveId = waveId });
                }

                var certExists = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT Id FROM dbo.UserWaveCertificates WHERE UserId = @UserId AND WaveId = @WaveId",
                    new { UserId = userId, WaveId = waveId });

                if (certExists != null)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaveCertificates 
                        SET CertificateCode = @CertCode,
                            EmailSent = 1,
                            FileUploaded = 1,
                            UploadedAt = ISNULL(UploadedAt, GETDATE()),
                            FileName = @FileName,
                            FileData = @FileData,
                            CreatedAt = ISNULL(CreatedAt, GETDATE())
                        WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { CertCode = certCode, FileName = savedFileName, FileData = pdfBytes, UserId = userId, WaveId = waveId });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, EmailSent, Score, CreatedAt, FileUploaded, UploadedAt, FileName, FileData, IsDownloaded, DownloadCount)
                        VALUES (@UserId, @WaveId, @CertCode, 1, NULL, GETDATE(), 1, GETDATE(), @FileName, @FileData, 0, 0)",
                        new { UserId = userId, WaveId = waveId, CertCode = certCode, FileName = savedFileName, FileData = pdfBytes });
                }

                return Json(new { success = true, message = $"تم إرسال البريد الإلكتروني بنجاح لحساب {userEmail} وحفظ الشهادة وكودها ({certCode}) على السيرفر." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "فشل إرسال البريد الإلكتروني: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> MoveUserToWave(string userId, int oldWaveId, int newWaveId)
        {
            if (string.IsNullOrEmpty(userId) || oldWaveId <= 0 || newWaveId <= 0)
            {
                return Json(new { success = false, message = "بيانات غير صالحة." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                await conn.ExecuteAsync(@"
                    UPDATE dbo.UserWaves 
                    SET IsActive = 0, IsDeactivated = 1 
                    WHERE UserId = @UserId AND WaveId = @OldWaveId",
                    new { UserId = userId, OldWaveId = oldWaveId });

                var siteLink = "http://41.33.149.186:5208";
                await _examService.AssignUsersToWaveAsync(newWaveId, new List<string> { userId }, siteLink);

                return Json(new { success = true, message = "تم تحويل المستخدم للويف الجديدة بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء التحويل: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> DeleteCertificate(string userId, int waveId)
        {
            if (string.IsNullOrEmpty(userId) || waveId <= 0)
            {
                return Json(new { success = false, message = "بيانات المستخدم أو الويف غير صحيحة." });
            }

            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();
                await EnsureCertificateTrackingColumnsAsync(conn);

                // 1. Fetch user & cert details before clearing
                var certInfo = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                    SELECT U.Id, U.UserCode, ISNULL(U.FullName, U.UserName) AS StudentName,
                           UWC.CertificateCode, UWC.FileName, UWC.Score, UWC.FileUploaded, UWC.EmailSent
                    FROM AspNetUsers U
                    LEFT JOIN dbo.UserWaveCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = @WaveId
                    WHERE U.Id = @UserId",
                    new { UserId = userId, WaveId = waveId });

                if (certInfo == null)
                {
                    return Json(new { success = false, message = "لم يتم العثور على بيانات المستخدم." });
                }

                string userCode = ((string)certInfo.UserCode ?? "").Trim();
                string fileName = ((string)certInfo.FileName ?? "").Trim();
                string certCode = ((string)certInfo.CertificateCode ?? "").Trim();
                string studentName = ((string)certInfo.StudentName ?? "المتدرب").Trim();

                // 2. Delete physical PDF files from server disk if present
                string webRoot = _env.WebRootPath ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
                string certsBaseDir = Path.Combine(webRoot, "uploads", "certificates");

                var candidatesToDelete = new List<string>();
                if (!string.IsNullOrEmpty(userCode))
                {
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, waveId.ToString(), $"{userCode}.pdf"));
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, $"{userCode}.pdf"));
                    string cleanedCode = userCode.Replace(" ", "");
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, waveId.ToString(), $"{cleanedCode}.pdf"));
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, $"{cleanedCode}.pdf"));
                }
                if (!string.IsNullOrEmpty(fileName))
                {
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, waveId.ToString(), fileName));
                    candidatesToDelete.Add(Path.Combine(certsBaseDir, fileName));
                }

                foreach (var path in candidatesToDelete.Distinct())
                {
                    try
                    {
                        if (System.IO.File.Exists(path))
                        {
                            System.IO.File.Delete(path);
                        }
                    }
                    catch { }
                }

                // 3. Update or clear dbo.UserWaveCertificates
                decimal score = 0;
                if (certInfo.Score != null)
                {
                    decimal.TryParse(certInfo.Score.ToString(), out score);
                }

                if (score > 0)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaveCertificates
                        SET FileUploaded = 0,
                            FileName = NULL,
                            FileData = NULL,
                            UploadedAt = NULL,
                            CertificateCode = NULL,
                            EmailSent = 0,
                            IsDownloaded = 0,
                            DownloadedAt = NULL,
                            DownloadCount = 0
                        WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { UserId = userId, WaveId = waveId });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        DELETE FROM dbo.UserWaveCertificates 
                        WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { UserId = userId, WaveId = waveId });
                }

                // 4. Also clear AspNetUsers.CertificateCode if it was set
                if (!string.IsNullOrEmpty(certCode))
                {
                    await conn.ExecuteAsync(@"
                        UPDATE AspNetUsers
                        SET CertificateCode = NULL
                        WHERE Id = @UserId AND (CertificateCode = @CertCode OR CertificateCode IS NULL)",
                        new { UserId = userId, CertCode = certCode });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        UPDATE AspNetUsers
                        SET CertificateCode = NULL
                        WHERE Id = @UserId",
                        new { UserId = userId });
                }

                return Json(new { 
                    success = true, 
                    message = $"تم حذف شهادة ({studentName}) من السيرفر وإلغاء حالة الإرسال بنجاح." 
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء حذف الشهادة: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateCertificateCode(string userId, int waveId, string certificateCode)
        {
            if (string.IsNullOrEmpty(userId) || waveId <= 0)
            {
                return Json(new { success = false, message = "بيانات المستخدم أو الويف غير صحيحة." });
            }

            try
            {
                var cleanCode = (certificateCode ?? "").Trim();
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var certExists = await conn.QueryFirstOrDefaultAsync<int?>(
                    "SELECT Id FROM dbo.UserWaveCertificates WHERE UserId = @UserId AND WaveId = @WaveId",
                    new { UserId = userId, WaveId = waveId });

                if (certExists != null)
                {
                    await conn.ExecuteAsync(@"
                        UPDATE dbo.UserWaveCertificates 
                        SET CertificateCode = @CertCode
                        WHERE UserId = @UserId AND WaveId = @WaveId",
                        new { CertCode = cleanCode, UserId = userId, WaveId = waveId });
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        INSERT INTO dbo.UserWaveCertificates (UserId, WaveId, CertificateCode, EmailSent, Score, CreatedAt)
                        VALUES (@UserId, @WaveId, @CertCode, 0, NULL, GETDATE())",
                        new { UserId = userId, WaveId = waveId, CertCode = cleanCode });
                }

                return Json(new { success = true, message = "تم تعديل وترحيل كود الشهادة (Serial Code) بنجاح.", newCode = cleanCode });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء تعديل كود الشهادة: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<IActionResult> UpdateWaveSerialFormat(int waveId, string mode, bool updateExistingCertificates = true)
        {
            if (waveId <= 0 || string.IsNullOrWhiteSpace(mode))
            {
                return Json(new { success = false, message = "بيانات الـ Wave أو الـ Mode غير صالحة." });
            }

            try
            {
                var cleanMode = mode.Trim();
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                await conn.ExecuteAsync(@"
                    IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('dbo.TrainingWaves') AND name = 'Mode')
                    BEGIN
                        ALTER TABLE dbo.TrainingWaves ADD Mode NVARCHAR(100) NULL;
                    END");

                bool isOnline = cleanMode.Equals("Online", StringComparison.OrdinalIgnoreCase);
                await conn.ExecuteAsync(@"
                    UPDATE dbo.TrainingWaves
                    SET Mode = @Mode, IsOnline = @IsOnline
                    WHERE Id = @WaveId",
                    new { Mode = cleanMode, IsOnline = isOnline ? 1 : 0, WaveId = waveId });

                int updatedCount = 0;
                if (updateExistingCertificates)
                {
                    var waveInfo = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                        SELECT WaveName, StartDate FROM dbo.TrainingWaves WHERE Id = @WaveId", new { WaveId = waveId });

                    if (waveInfo != null)
                    {
                        string waveName = (string)waveInfo.WaveName ?? "";
                        DateTime waveDate = waveInfo.StartDate ?? DateTime.Now;
                        string yearStr = waveDate.Year.ToString();

                        string waveNumStr = "001";
                        var digits = new string(waveName.Where(char.IsDigit).ToArray());
                        if (!string.IsNullOrEmpty(digits))
                        {
                            waveNumStr = digits.PadLeft(3, '0');
                        }
                        else
                        {
                            waveNumStr = waveId.ToString().PadLeft(3, '0');
                        }

                        var certUsers = await conn.QueryAsync<dynamic>(@"
                            SELECT UWC.UserId, U.UserCode
                            FROM dbo.UserWaveCertificates UWC
                            INNER JOIN dbo.AspNetUsers U ON UWC.UserId = U.Id
                            WHERE UWC.WaveId = @WaveId", new { WaveId = waveId });

                        string serialMode = ExtractModeForSerial(cleanMode, false);
                        foreach (var u in certUsers)
                        {
                            string uid = (string)u.UserId;
                            string userCodeStr = (string)u.UserCode ?? "0000";
                            string newCertCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{serialMode}-{userCodeStr}";

                            await conn.ExecuteAsync(@"
                                UPDATE dbo.UserWaveCertificates
                                SET CertificateCode = @CertCode
                                WHERE UserId = @UserId AND WaveId = @WaveId",
                                new { CertCode = newCertCode, UserId = uid, WaveId = waveId });
                            updatedCount++;
                        }
                    }
                }

                return Json(new { success = true, message = $"تم تحديث نمط سيريال الويف إلى ({cleanMode}) وتطبيق التعديل على {updatedCount} شهادة بنجاح." });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء تحديث سيريال الويف: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> ExportCertificatesToExcel(int? waveId, int? year = null, int? branchId = null)
        {
            using var conn = new SqlConnection(_connectionString);
            await EnsureCertificateTrackingColumnsAsync(conn);
            var waves = (await _examService.GetAllWavesAsync()).ToList();

            if (year.HasValue && year.Value > 0)
            {
                waves = waves.Where(w => w.StartDate.HasValue && w.StartDate.Value.Year == year.Value).ToList();
            }

            int selectedWaveId = waveId ?? 0;
            if (selectedWaveId == 0)
            {
                selectedWaveId = waves.FirstOrDefault()?.Id ?? 0;
            }

            var waveIds = selectedWaveId == -1 ? waves.Select(w => w.Id).ToList() : new List<int> { selectedWaveId };
            if (!waveIds.Any())
            {
                return BadRequest("No data available to export.");
            }

            var sql = @"
                WITH UserRoles AS (
                    SELECT UR.UserId,
                           MAX(R.Name) as RoleName
                    FROM AspNetUserRoles UR
                    JOIN AspNetRoles R ON UR.RoleId = R.Id
                    GROUP BY UR.UserId
                ),
                DistinctUserWaves AS (
                    SELECT UserId, WaveId,
                           ROW_NUMBER() OVER (PARTITION BY UserId, WaveId ORDER BY Id DESC) as rn
                    FROM dbo.UserWaves
                    WHERE WaveId IN @WaveIds AND IsActive = 1
                ),
                DistinctCertificates AS (
                    SELECT *,
                           ROW_NUMBER() OVER (
                               PARTITION BY UserId, WaveId 
                               ORDER BY 
                                   CASE WHEN ISNULL(FileUploaded, 0) = 1 THEN 1 ELSE 2 END,
                                   CASE WHEN CertificateCode IS NOT NULL AND CertificateCode <> '' THEN 1 ELSE 2 END,
                                   ISNULL(Score, 0) DESC,
                                   CreatedAt DESC,
                                   Id DESC
                           ) as rn
                    FROM dbo.UserWaveCertificates
                    WHERE WaveId IN @WaveIds
                )
                SELECT 
                    U.Id, 
                    ISNULL(NULLIF(U.FullName, ''), U.UserName) as StudentName, 
                    U.Email as StudentEmail, 
                    U.UserCode, 
                    B.BranchName, 
                    W.WaveName, 
                    UW.WaveId as WaveId,
                    COALESCE(UR.RoleName, 'User') as RoleName,
                    UWC.CertificateCode, 
                    ISNULL(UWC.Score, 0) as Score, 
                    ISNULL(UWC.EmailSent, 0) as EmailSent, 
                    W.StartDate as ActualStartTime,
                    CASE WHEN ISNULL(UWC.FileUploaded, 0) = 1 OR (UWC.FileData IS NOT NULL AND DATALENGTH(UWC.FileData) > 0) THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END as CertificateUploaded,
                    UWC.UploadedAt as UploadedAt,
                    ISNULL(UWC.IsDownloaded, 0) as IsDownloaded,
                    UWC.DownloadedAt as DownloadedAt,
                    ISNULL(UWC.DownloadCount, 0) as DownloadCount
                FROM DistinctUserWaves UW
                INNER JOIN AspNetUsers U ON UW.UserId = U.Id
                INNER JOIN TrainingWaves W ON UW.WaveId = W.Id
                LEFT JOIN Branches B ON U.BranchId = B.Id
                LEFT JOIN UserRoles UR ON U.Id = UR.UserId
                LEFT JOIN DistinctCertificates UWC ON U.Id = UWC.UserId AND UWC.WaveId = UW.WaveId AND UWC.rn = 1
                WHERE UW.rn = 1";

            var results = (await conn.QueryAsync<Exam.DTOs.ExamResultRowDto>(sql, new { WaveIds = waveIds })).ToList();

            if (User.IsInRole("Branch Manager") || User.IsInRole("Branch Supervisor"))
            {
                var currentUser = await _userManager.GetUserAsync(User);
                if (currentUser != null && currentUser.BranchId.HasValue)
                {
                    var branchName = await conn.QueryFirstOrDefaultAsync<string>(
                        "SELECT BranchName FROM Branches WHERE Id = @Id", 
                        new { Id = currentUser.BranchId.Value });
                        
                    if (!string.IsNullOrEmpty(branchName))
                        results = results.Where(r => string.Equals(r.BranchName, branchName, StringComparison.OrdinalIgnoreCase)).ToList();
                    else
                        results = new List<Exam.DTOs.ExamResultRowDto>();
                }
                else
                    results = new List<Exam.DTOs.ExamResultRowDto>();
            }

            if (branchId.HasValue && branchId.Value > 0)
            {
                var branches = await _examService.GetAllBranchesAsync();
                var selectedBranch = branches.FirstOrDefault(b => b.Id == branchId.Value.ToString());
                if (selectedBranch != null)
                {
                    results = results.Where(r => string.Equals(r.BranchName, selectedBranch.BranchName, StringComparison.OrdinalIgnoreCase)).ToList();
                }
            }

            foreach (var row in results)
            {
                bool hasCertCode = !string.IsNullOrWhiteSpace(row.CertificateCode) && row.CertificateCode.Trim() != "/";
                if (hasCertCode || row.Score > 75 || row.CertificateUploaded)
                {
                    string wName = row.WaveName ?? "";
                    DateTime wDate = row.ActualStartTime ?? DateTime.Now;
                    string yearStr = wDate.Year.ToString();
                    string waveNumStr = "001";
                    var digits = new string(wName.Where(char.IsDigit).ToArray());
                    if (!string.IsNullOrEmpty(digits)) waveNumStr = digits.PadLeft(3, '0');

                    var matchingWave = waves.FirstOrDefault(w => w.WaveName == row.WaveName || w.Id == selectedWaveId);
                    string modeStr = matchingWave?.Mode;
                    bool isOnline = matchingWave?.IsOnline ?? (wName.ToLower().Contains("online") || wName.Contains("أونلاين") || wName.Contains("اونلاين"));
                    string modeCode = ExtractModeForSerial(modeStr, isOnline);
                    string uCode = string.IsNullOrWhiteSpace(row.UserCode) ? "0000" : row.UserCode.Trim();

                    if (!hasCertCode)
                    {
                        row.CertificateCode = $"WTTA-{yearStr}-{waveNumStr}-PB-{modeCode}-{uCode}";
                    }
                    row.Status = row.Score > 75 ? "Passed with Cert" : "Certified in System";
                }
                else if (row.Score >= 70 && row.Score <= 75)
                {
                    row.CertificateCode = "--";
                    row.Status = "Passed without Cert";
                }
                else if (row.Score > 0 && row.Score < 70)
                {
                    row.CertificateCode = "--";
                    row.Status = "Failed";
                }
                else
                {
                    row.CertificateCode = "--";
                    row.Status = "Not Certified";
                }
            }

            using (var workbook = new XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Certificates Data");

                string[] headers = new[] { "User Code", "Personnel Name", "Email", "Role", "Wave", "Branch", "Status", "Score", "Certificate Code", "Server Upload Status", "Downloaded By Trainee", "Downloaded At", "Email Sent" };
                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(1, i + 1).Value = headers[i];
                }

                var headerRange = worksheet.Range(1, 1, 1, headers.Length);
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#059669");
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                int rowIdx = 2;
                foreach (var item in results)
                {
                    worksheet.Cell(rowIdx, 1).Value = item.UserCode ?? "";
                    worksheet.Cell(rowIdx, 2).Value = item.StudentName ?? "";
                    worksheet.Cell(rowIdx, 3).Value = item.StudentEmail ?? "";
                    worksheet.Cell(rowIdx, 4).Value = item.RoleName ?? "";
                    worksheet.Cell(rowIdx, 5).Value = item.WaveName ?? "";
                    worksheet.Cell(rowIdx, 6).Value = item.BranchName ?? "";
                    worksheet.Cell(rowIdx, 7).Value = item.Status ?? "--";
                    worksheet.Cell(rowIdx, 8).Value = item.Score > 0 ? $"{item.Score:0.0}%" : "--";
                    worksheet.Cell(rowIdx, 9).Value = item.CertificateCode ?? "--";
                    worksheet.Cell(rowIdx, 10).Value = item.CertificateUploaded ? "Uploaded on Server" : "Not Uploaded Yet";
                    worksheet.Cell(rowIdx, 11).Value = item.IsDownloaded ? $"Downloaded ({item.DownloadCount}x)" : "Not Downloaded Yet";
                    worksheet.Cell(rowIdx, 12).Value = item.DownloadedAt.HasValue ? item.DownloadedAt.Value.ToString("yyyy-MM-dd hh:mm tt") : "--";
                    worksheet.Cell(rowIdx, 13).Value = item.EmailSent ? "Email Sent" : "Email Not Sent";

                    rowIdx++;
                }

                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                var content = stream.ToArray();
                string fileName = $"Certificates_Data_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        private static string ExtractModeForSerial(string? mode, bool isOnlineFallback = false)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                return isOnlineFallback ? "ON" : "Off";
            }

            mode = mode.Trim();
            var match = System.Text.RegularExpressions.Regex.Match(mode, @"\(([^)]+)\)");
            if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
            {
                return match.Groups[1].Value.Trim();
            }

            if (mode.Equals("Online", StringComparison.OrdinalIgnoreCase)) return "ON";
            if (mode.Equals("Offline", StringComparison.OrdinalIgnoreCase)) return "Off";
            if (mode.Equals("Onsite", StringComparison.OrdinalIgnoreCase)) return "ONS";
            if (mode.Equals("Hybrid", StringComparison.OrdinalIgnoreCase)) return "HYB";
            if (mode.Equals("VIP", StringComparison.OrdinalIgnoreCase)) return "VIP";

            return mode;
        }

        [HttpGet]
        public async Task<IActionResult> GetWaveAnalyticsData(int? waveId)
        {
            var result = await FetchWaveAnalyticsAsync(waveId);
            return Json(result);
        }

        [HttpGet]
        public async Task<IActionResult> GetWaveTopicAnalyticsData(int? waveId)
        {
            using var conn = new SqlConnection(_connectionString);
            int targetWaveId = waveId ?? 0;

            var waves = (await conn.QueryAsync<dynamic>("SELECT Id, WaveName, ISNULL(IsActive, 1) as IsActive FROM dbo.TrainingWaves ORDER BY Id DESC")).ToList();

            var topicPerfSql = @"
                SELECT 
                    C.CategoryName,
                    T.TopicName,
                    COUNT(DISTINCT Q.Id) as QuestionCount,
                    COUNT(USQ.Id) as TotalAnswers,
                    SUM(CASE WHEN USQ.IsCorrect = 1 THEN 1 ELSE 0 END) as CorrectAnswers
                FROM dbo.Topics T
                JOIN dbo.Categories C ON T.CategoryId = C.Id
                LEFT JOIN dbo.Questions Q ON Q.TopicId = T.Id
                LEFT JOIN dbo.UserSeenQuestions USQ ON USQ.QuestionId = Q.Id
                LEFT JOIN dbo.UserExamAttempts UEA ON USQ.AttemptId = UEA.Id
                LEFT JOIN dbo.Exams E ON UEA.ExamId = E.Id
                WHERE (@WaveId = 0 OR @WaveId IS NULL OR E.WaveId = @WaveId OR E.WaveId IS NULL)
                GROUP BY C.CategoryName, T.TopicName
                ORDER BY C.CategoryName, T.TopicName";

            var topicPerfRows = (await conn.QueryAsync<dynamic>(topicPerfSql, new { WaveId = targetWaveId })).ToList();

            var sessionAttendanceSql = @"
                SELECT 
                    S.Id as SessionId,
                    S.SessionName,
                    S.SessionDate,
                    ISNULL(W.WaveName, N'عام / Global') as WaveName,
                    ISNULL((
                        CASE 
                            WHEN S.WaveId IS NOT NULL AND S.WaveId > 0 THEN (SELECT COUNT(DISTINCT UW.UserId) FROM dbo.UserWaves UW WHERE UW.WaveId = S.WaveId)
                            ELSE (SELECT COUNT(DISTINCT UA.UserId) FROM dbo.UserAttendance UA WHERE UA.SessionId = S.Id)
                        END
                    ), 0) as RawEnrolled,
                    ISNULL((SELECT COUNT(DISTINCT UA.UserId) FROM dbo.UserAttendance UA WHERE UA.SessionId = S.Id AND UA.IsPresent = 1), 0) as PresentCount
                FROM dbo.AttendanceSessions S
                LEFT JOIN dbo.TrainingWaves W ON S.WaveId = W.Id
                WHERE (@WaveId = 0 OR @WaveId IS NULL OR S.WaveId = @WaveId)
                ORDER BY S.SessionDate DESC";

            var sessionRows = (await conn.QueryAsync<dynamic>(sessionAttendanceSql, new { WaveId = targetWaveId })).ToList();

            var categoryAnalytics = topicPerfRows
                .GroupBy(r => (string)r.CategoryName ?? "General")
                .Select(g => new
                {
                    categoryName = g.Key,
                    totalQuestions = g.Sum(r => (int)r.QuestionCount),
                    totalAnswers = g.Sum(r => (int)r.TotalAnswers),
                    correctAnswers = g.Sum(r => (int)r.CorrectAnswers),
                    masteryRate = g.Sum(r => (int)r.TotalAnswers) > 0 
                        ? Math.Round((double)g.Sum(r => (int)r.CorrectAnswers) * 100.0 / g.Sum(r => (int)r.TotalAnswers), 1) 
                        : 0.0,
                    topics = g.Select(t => new
                    {
                        topicName = (string)t.TopicName,
                        questionCount = (int)t.QuestionCount,
                        totalAnswers = (int)t.TotalAnswers,
                        correctAnswers = (int)t.CorrectAnswers,
                        accuracyRate = (int)t.TotalAnswers > 0 ? Math.Round((double)(int)t.CorrectAnswers * 100.0 / (int)t.TotalAnswers, 1) : 0.0
                    }).ToList()
                }).ToList();

            var sessionAnalytics = sessionRows.Select(s => {
                int rawEnrolled = Convert.ToInt32(s.RawEnrolled);
                int present = Convert.ToInt32(s.PresentCount);
                int totalEnrolled = Math.Max(rawEnrolled, present);
                int absent = totalEnrolled > present ? totalEnrolled - present : 0;
                double attRate = totalEnrolled > 0 ? Math.Round((double)present * 100.0 / totalEnrolled, 1) : 0.0;
                return new
                {
                    sessionId = Convert.ToInt32(s.SessionId),
                    sessionName = (string)s.SessionName ?? "",
                    sessionDate = s.SessionDate != null ? ((DateTime)s.SessionDate).ToString("yyyy-MM-dd") : "",
                    waveName = (string)s.WaveName ?? "",
                    totalEnrolled = totalEnrolled,
                    presentCount = present,
                    absentCount = absent,
                    attendanceRate = attRate
                };
            }).ToList();

            return Json(new
            {
                selectedWaveId = targetWaveId,
                waves = waves.Select(w => new { id = (int)w.Id, waveName = (string)w.WaveName + (w.IsActive == true ? " (Active)" : " (Done)") }).ToList(),
                categories = categoryAnalytics,
                sessions = sessionAnalytics
            });
        }

        public async Task<WaveAnalyticsResultDto> FetchWaveAnalyticsAsync(int? waveId)
        {
            using var conn = new SqlConnection(_connectionString);
            var waves = (await conn.QueryAsync<dynamic>("SELECT Id, WaveName, ISNULL(IsActive, 1) as IsActive FROM dbo.TrainingWaves WITH (NOLOCK) ORDER BY Id DESC")).ToList();

            int targetWaveId = waveId ?? 0;

            var sql = @"
                SELECT 
                    U.Id as UserId,
                    ISNULL(U.FullName, U.UserName) as StudentName,
                    ISNULL(B.BranchName, N'بدون فرع / Global') as BranchName,
                    ISNULL(CASE WHEN LOWER(R.Name) = 'pharmacist' OR R.Name LIKE N'%صيدل%' THEN 'Pharmacist'
                                WHEN LOWER(R.Name) = 'assistant' OR R.Name LIKE N'%مساعد%' THEN 'Assistant'
                                ELSE 'Other' END, 'Other') as RoleCategory,
                    W.Id as WaveId,
                    W.WaveName,
                    wc.Score as CertScore,
                    wc.CertificateCode
                FROM UserWaves UW WITH (NOLOCK)
                JOIN AspNetUsers U WITH (NOLOCK) ON UW.UserId = U.Id
                JOIN TrainingWaves W WITH (NOLOCK) ON UW.WaveId = W.Id
                LEFT JOIN AspNetUserRoles UR WITH (NOLOCK) ON U.Id = UR.UserId
                LEFT JOIN AspNetRoles R WITH (NOLOCK) ON UR.RoleId = R.Id
                LEFT JOIN Branches B WITH (NOLOCK) ON U.BranchId = B.Id
                LEFT JOIN UserWaveCertificates wc WITH (NOLOCK) ON wc.UserId = U.Id AND wc.WaveId = W.Id
                WHERE (@WaveId IS NULL OR @WaveId = 0 OR W.Id = @WaveId)
                  AND ISNULL(UW.IsDeactivated, 0) = 0
                  AND ISNULL(UW.IsActive, 1) = 1
                  AND ISNULL(UW.ApprovalStatus, 'Approved') = 'Approved'";

            var rows = (await conn.QueryAsync<dynamic>(sql, new { WaveId = targetWaveId })).ToList();

            var result = new WaveAnalyticsResultDto
            {
                SelectedWaveId = targetWaveId,
                Waves = waves.Select(w => new { id = (int)w.Id, waveName = (string)w.WaveName + (w.IsActive == true ? " (Active)" : " (Done)") }).Cast<dynamic>().ToList()
            };

            result.TotalStudents = rows.Count;

            var branchMap = new Dictionary<string, BranchAnalyticsDto>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in rows)
            {
                double score = -1;
                if (r.CertScore != null) score = Convert.ToDouble(r.CertScore);

                if (score > 100 && score <= 1000) score = Math.Round(score / 10.0, 2);
                else if (score > 1000) score = Math.Round(score / 100.0, 2);
                else if (score <= 1.0 && score > 0) score = Math.Round(score * 100.0, 2);

                string status = "NotExamined";
                if (score > 75) status = "Certified";
                else if (score >= 70 && score <= 75) status = "PassedNoCert";
                else if (score > 0 && score < 70) status = "Failed";
                else status = "NotExamined";

                if (status == "Certified") result.CertifiedCount++;
                else if (status == "PassedNoCert") result.PassedNoCertCount++;
                else if (status == "Failed") result.FailedCount++;
                else result.NotExaminedCount++;

                string role = (string)r.RoleCategory ?? "Other";
                RoleAnalyticsDto rStats = role == "Pharmacist" ? result.PharmacistStats : (role == "Assistant" ? result.AssistantStats : result.OtherRoleStats);
                rStats.Total++;
                if (status == "Certified") rStats.Certified++;
                else if (status == "PassedNoCert") rStats.PassedNoCert++;
                else if (status == "Failed") rStats.Failed++;
                else rStats.NotExamined++;

                string branch = (string)r.BranchName ?? "بدون فرع / Global";
                if (!branchMap.TryGetValue(branch, out var bDto))
                {
                    bDto = new BranchAnalyticsDto { BranchName = branch };
                    branchMap[branch] = bDto;
                }
                bDto.Total++;
                if (status == "Certified") bDto.Certified++;
                else if (status == "PassedNoCert") bDto.PassedNoCert++;
                else if (status == "Failed") bDto.Failed++;
                else bDto.NotExamined++;
            }

            int totalExamined = result.CertifiedCount + result.PassedNoCertCount + result.FailedCount;
            result.PassRate = totalExamined > 0 ? Math.Round((double)(result.CertifiedCount + result.PassedNoCertCount) / totalExamined * 100, 1) : 0;

            CalculateRolePassRate(result.PharmacistStats);
            CalculateRolePassRate(result.AssistantStats);
            CalculateRolePassRate(result.OtherRoleStats);

            foreach (var b in branchMap.Values)
            {
                int bExamined = b.Certified + b.PassedNoCert + b.Failed;
                b.PassRate = bExamined > 0 ? Math.Round((double)(b.Certified + b.PassedNoCert) / bExamined * 100, 1) : 0;
            }

            result.BranchStats = branchMap.Values.OrderByDescending(b => b.Total).ToList();

            var monthlySql = @"
                SELECT 
                    CONCAT(SUBSTRING(DATENAME(month, MIN(W.StartDate)), 1, 3), ' ', YEAR(MIN(W.StartDate))) as MonthLabel,
                    MIN(W.StartDate) as MonthDate,
                    COUNT(UW.UserId) as TotalTrainees,
                    SUM(CASE WHEN wc.Score > 75 THEN 1 ELSE 0 END) as CertifiedCount,
                    SUM(CASE WHEN wc.Score >= 70 AND wc.Score <= 75 THEN 1 ELSE 0 END) as PassedNoCertCount,
                    SUM(CASE WHEN wc.Score > 0 AND wc.Score < 70 THEN 1 ELSE 0 END) as FailedCount
                FROM TrainingWaves W WITH (NOLOCK)
                JOIN UserWaves UW WITH (NOLOCK) ON W.Id = UW.WaveId
                LEFT JOIN UserWaveCertificates wc WITH (NOLOCK) ON wc.UserId = UW.UserId AND wc.WaveId = W.Id
                WHERE W.StartDate IS NOT NULL
                  AND ISNULL(UW.IsDeactivated, 0) = 0
                  AND ISNULL(UW.IsActive, 1) = 1
                  AND ISNULL(UW.ApprovalStatus, 'Approved') = 'Approved'
                GROUP BY YEAR(W.StartDate), MONTH(W.StartDate)
                ORDER BY MIN(W.StartDate) ASC";

            var monthlyRows = (await conn.QueryAsync<dynamic>(monthlySql)).ToList();
            var monthlyTrends = new List<MonthlyTrendDto>();
            foreach (var m in monthlyRows)
            {
                int total = Convert.ToInt32(m.TotalTrainees);
                int cert = Convert.ToInt32(m.CertifiedCount);
                int passNoCert = Convert.ToInt32(m.PassedNoCertCount);
                int failed = Convert.ToInt32(m.FailedCount);
                int examined = cert + passNoCert + failed;
                double pr = examined > 0 ? Math.Round((double)(cert + passNoCert) / examined * 100.0, 1) : 0;
                monthlyTrends.Add(new MonthlyTrendDto
                {
                    MonthLabel = Convert.ToString(m.MonthLabel) ?? "",
                    TotalTrainees = total,
                    CertifiedCount = cert,
                    PassedNoCertCount = passNoCert,
                    FailedCount = failed,
                    PassRate = pr
                });
            }
            result.MonthlyTrends = monthlyTrends;

            var sessionAttendanceSql = @"
                WITH WaveUserCounts AS (
                    SELECT WaveId, COUNT(DISTINCT UserId) as EnrolledCount
                    FROM dbo.UserWaves WITH (NOLOCK)
                    WHERE (@WaveId = 0 OR WaveId = @WaveId)
                    GROUP BY WaveId
                ),
                SessionAttendanceAgg AS (
                    SELECT SessionId, 
                           COUNT(DISTINCT UserId) as TotalPresent
                    FROM dbo.UserAttendance WITH (NOLOCK)
                    WHERE IsPresent = 1
                    GROUP BY SessionId
                ),
                SessionRawEnrolled AS (
                    SELECT SessionId,
                           COUNT(DISTINCT UserId) as TotalEnrolled
                    FROM dbo.UserAttendance WITH (NOLOCK)
                    GROUP BY SessionId
                )
                SELECT " + (targetWaveId == 0 ? "TOP 25 " : "") + @"
                    S.Id as SessionId,
                    S.SessionName,
                    S.SessionDate,
                    ISNULL(W.WaveName, N'عام / Global') as WaveName,
                    ISNULL(
                        CASE 
                            WHEN S.WaveId IS NOT NULL AND S.WaveId > 0 THEN WUC.EnrolledCount
                            ELSE SRE.TotalEnrolled
                        END, 0
                    ) as RawEnrolled,
                    ISNULL(SAA.TotalPresent, 0) as PresentCount
                FROM dbo.AttendanceSessions S WITH (NOLOCK)
                LEFT JOIN dbo.TrainingWaves W WITH (NOLOCK) ON S.WaveId = W.Id
                LEFT JOIN WaveUserCounts WUC ON S.WaveId = WUC.WaveId
                LEFT JOIN SessionAttendanceAgg SAA ON S.Id = SAA.SessionId
                LEFT JOIN SessionRawEnrolled SRE ON S.Id = SRE.SessionId
                WHERE (@WaveId IS NULL OR @WaveId = 0 OR S.WaveId = @WaveId)
                ORDER BY S.SessionDate DESC";

            var sessionRows = (await conn.QueryAsync<dynamic>(sessionAttendanceSql, new { WaveId = targetWaveId })).ToList();
            var sessionStats = new List<WaveSessionAttendanceDto>();
            foreach (var s in sessionRows)
            {
                int rawEnrolled = Convert.ToInt32(s.RawEnrolled);
                int present = Convert.ToInt32(s.PresentCount);
                int totalEnrolled = Math.Max(rawEnrolled, present);
                int absent = totalEnrolled > present ? totalEnrolled - present : 0;
                double rate = totalEnrolled > 0 ? Math.Round((double)present / totalEnrolled * 100.0, 1) : 0;
                sessionStats.Add(new WaveSessionAttendanceDto
                {
                    SessionId = Convert.ToInt32(s.SessionId),
                    SessionName = Convert.ToString(s.SessionName) ?? "",
                    SessionDate = s.SessionDate != null ? ((DateTime)s.SessionDate).ToString("yyyy-MM-dd") : "",
                    TotalEnrolled = totalEnrolled,
                    PresentCount = present,
                    AbsentCount = absent,
                    AttendanceRate = rate
                });
            }
            result.SessionAttendanceStats = sessionStats;

            return result;
        }

        [HttpGet]
        public async Task<IActionResult> GetTrainee360Data(string userId)
        {
            if (string.IsNullOrEmpty(userId))
                return BadRequest("UserId is required.");

            using var conn = new SqlConnection(_connectionString);

            var currentUser = await _userManager.GetUserAsync(User);
            var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);

            // 1. User Header & Basic Info
            var userSql = @"
                SELECT 
                    U.Id as UserId,
                    ISNULL(U.FullName, U.UserName) as FullName,
                    U.UserName,
                    U.Email,
                    U.PhoneNumber,
                    U.UserCode,
                    ISNULL(B.BranchName, N'بدون فرع / Global') as BranchName,
                    ISNULL((
                        SELECT TOP 1 R.Name 
                        FROM AspNetUserRoles UR 
                        JOIN AspNetRoles R ON UR.RoleId = R.Id 
                        WHERE UR.UserId = U.Id
                    ), 'Student') as RoleName
                FROM AspNetUsers U
                LEFT JOIN Branches B ON U.BranchId = B.Id
                WHERE U.Id = @UserId";

            var user = await conn.QueryFirstOrDefaultAsync<Trainee360UserDto>(userSql, new { UserId = userId });
            if (user == null)
                return NotFound("User not found.");

            // Security Check for Branch Managers and Branch Supervisors
            if (allowedBranches != null)
            {
                if (!allowedBranches.Any(b => string.Equals(b, user.BranchName, StringComparison.OrdinalIgnoreCase)))
                {
                    return BadRequest("You do not have permission to view trainee details outside your assigned branch(es).");
                }
            }

            // 2. Weekly Exam Attempts Log
            var examsSql = @"
                SELECT 
                    uea.Id as AttemptId,
                    e.Title as ExamTitle,
                    ISNULL(w.WaveName, N'General') as WaveName,
                    uea.AttemptNumber,
                    uea.Score,
                    uea.FinalScore,
                    COALESCE(
                        CASE WHEN uea.Score > 0 AND uea.FinalScore > 0 THEN CAST(ROUND((uea.FinalScore / uea.Score) * 100.0, 0) AS INT) ELSE NULL END,
                        NULLIF(e.TotalQuestionsToShow, 0),
                        (SELECT NULLIF(SUM(q.Points), 0) FROM UserSeenQuestions usq JOIN Questions q ON usq.QuestionId = q.Id WHERE usq.AttemptId = uea.Id),
                        NULLIF(e.TotalPoints, 0),
                        10
                    ) as TotalPoints,
                    uea.IsPassed,
                    uea.Status,
                    uea.StartTime,
                    uea.EndTime,
                    uea.DurationInMinutes,
                    uea.CertificateCode
                FROM UserExamAttempts uea
                JOIN Exams e ON uea.ExamId = e.Id
                LEFT JOIN TrainingWaves w ON e.WaveId = w.Id
                WHERE uea.UserId = @UserId
                ORDER BY uea.StartTime DESC";

            var examAttempts = (await conn.QueryAsync<Trainee360ExamAttemptDto>(examsSql, new { UserId = userId })).ToList();

            // 3. Assignment Submissions & Tasks
            var assignmentsSql = @"
                SELECT 
                    saa.Id as AttemptId,
                    a.Title as AssignmentTitle,
                    ISNULL(w.WaveName, N'General') as WaveName,
                    saa.Score,
                    saa.Status,
                    saa.StartTime,
                    saa.EndTime
                FROM StudentAssignmentAttempts saa
                JOIN Assignments a ON saa.AssignmentId = a.Id
                LEFT JOIN TrainingWaves w ON a.WaveId = w.Id
                WHERE saa.UserId = @UserId
                ORDER BY saa.StartTime DESC";

            var assignmentAttempts = (await conn.QueryAsync<Trainee360AssignmentAttemptDto>(assignmentsSql, new { UserId = userId })).ToList();

            // 4. Wave Enrolments & Certification Journeys
            var wavesSql = @"
                SELECT 
                    w.Id as WaveId,
                    w.WaveName,
                    uw.JoinDate,
                    uw.IsActive,
                    wc.Score as CertScore,
                    wc.CertificateCode,
                    wc.CreatedAt as CertCreatedAt
                FROM UserWaves uw
                JOIN TrainingWaves w ON uw.WaveId = w.Id
                LEFT JOIN UserWaveCertificates wc ON wc.UserId = uw.UserId AND wc.WaveId = w.Id
                WHERE uw.UserId = @UserId
                ORDER BY w.StartDate DESC";

            var waveJourneys = (await conn.QueryAsync<Trainee360WaveJourneyDto>(wavesSql, new { UserId = userId })).ToList();

            return Json(new
            {
                user,
                examAttempts,
                assignmentAttempts,
                waveJourneys
            });
        }

        [HttpGet]
        public async Task<IActionResult> TraineeProfile(string? userId)
        {
            ViewBag.InitialUserId = userId ?? "";
            return View();
        }

        [HttpGet]
        public async Task<IActionResult> SearchTrainees(string query)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(query))
                    return Json(new List<TraineeSearchResultDto>());

                using var conn = new SqlConnection(_connectionString);

                var currentUser = await _userManager.GetUserAsync(User);
                var allowedBranches = await GetAllowedBranchNamesForUserAsync(currentUser, conn);

                if (allowedBranches != null && !allowedBranches.Any())
                {
                    return Json(new List<TraineeSearchResultDto>());
                }

                var sql = @"
                    SELECT TOP 15
                        U.Id as UserId,
                        ISNULL(U.FullName, U.UserName) as FullName,
                        ISNULL(U.UserCode, N'--') as UserCode,
                        ISNULL(B.BranchName, N'بدون فرع') as BranchName,
                        ISNULL((
                            SELECT TOP 1 R.Name 
                            FROM AspNetUserRoles UR 
                            JOIN AspNetRoles R ON UR.RoleId = R.Id 
                            WHERE UR.UserId = U.Id
                        ), 'Student') as RoleName
                    FROM AspNetUsers U
                    LEFT JOIN Branches B ON U.BranchId = B.Id
                    WHERE (U.FullName LIKE @Q OR U.UserName LIKE @Q OR U.UserCode LIKE @Q)";

                if (allowedBranches != null)
                {
                    sql += " AND B.BranchName IN @AllowedBranches";
                }

                sql += " ORDER BY U.FullName";

                var list = await conn.QueryAsync<TraineeSearchResultDto>(sql, new { 
                    Q = $"%{query.Trim()}%",
                    AllowedBranches = allowedBranches
                });

                return Json(list);
            }
            catch (Exception ex)
            {
                return Json(new { error = ex.Message, stackTrace = ex.StackTrace });
            }
        }

        [HttpGet("Admin/DownloadCertificatesTemplate")]
        public IActionResult DownloadCertificatesTemplate()
        {
            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var ws = workbook.Worksheets.Add("Certificates");

            var headers = new[] { "UserCode", "WaveName", "Score", "FullName" };
            for (int i = 0; i < headers.Length; i++)
            {
                var cell = ws.Cell(1, i + 1);
                cell.Value = headers[i];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
                cell.Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#059669");
                cell.Style.Alignment.Horizontal = ClosedXML.Excel.XLAlignmentHorizontalValues.Center;
            }

            // Sample rows
            ws.Cell(2, 1).Value = "5671";
            ws.Cell(2, 2).Value = "WAVE 17";
            ws.Cell(2, 3).Value = 92.5;
            ws.Cell(2, 4).Value = "أحمد محمد علي";

            ws.Cell(3, 1).Value = "6538";
            ws.Cell(3, 2).Value = "WAVE 17";
            ws.Cell(3, 3).Value = 88;
            ws.Cell(3, 4).Value = "إيمان مجدي";

            ws.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "CertificatesImportTemplate.xlsx");
        }

        private static void CalculateRolePassRate(RoleAnalyticsDto r)
        {
            int examined = r.Certified + r.PassedNoCert + r.Failed;
            r.PassRate = examined > 0 ? Math.Round((double)(r.Certified + r.PassedNoCert) / examined * 100, 1) : 0;
        }
    }

    public class TraineeSearchResultDto
    {
        public string UserId { get; set; } = "";
        public string FullName { get; set; } = "";
        public string UserCode { get; set; } = "";
        public string BranchName { get; set; } = "";
        public string RoleName { get; set; } = "";
    }

    public class Trainee360UserDto
    {
        public string Id { get; set; } = "";
        public string FullName { get; set; } = "";
        public string UserName { get; set; } = "";
        public string UserCode { get; set; } = "";
        public string BranchName { get; set; } = "";
        public string RoleName { get; set; } = "";
        public string PhoneNumber { get; set; } = "";
    }

    public class Trainee360ExamAttemptDto
    {
        public int AttemptId { get; set; }
        public string ExamTitle { get; set; } = "";
        public string WaveName { get; set; } = "";
        public int AttemptNumber { get; set; }
        public double? Score { get; set; }
        public double? FinalScore { get; set; }
        public double? TotalPoints { get; set; }
        public bool? IsPassed { get; set; }
        public string Status { get; set; } = "";
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
        public int? DurationInMinutes { get; set; }
        public string CertificateCode { get; set; } = "";
    }

    public class Trainee360AssignmentAttemptDto
    {
        public int AttemptId { get; set; }
        public string AssignmentTitle { get; set; } = "";
        public string WaveName { get; set; } = "";
        public double? Score { get; set; }
        public string Status { get; set; } = "";
        public DateTime? StartTime { get; set; }
        public DateTime? EndTime { get; set; }
    }

    public class Trainee360WaveJourneyDto
    {
        public int WaveId { get; set; }
        public string WaveName { get; set; } = "";
        public DateTime? JoinDate { get; set; }
        public bool IsActive { get; set; }
        public double? CertScore { get; set; }
        public string CertificateCode { get; set; } = "";
        public DateTime? CertCreatedAt { get; set; }
    }

    public class WaveAnalyticsResultDto
    {
        public int SelectedWaveId { get; set; }
        public List<dynamic> Waves { get; set; } = new();
        public int TotalStudents { get; set; }
        public int CertifiedCount { get; set; }
        public int PassedNoCertCount { get; set; }
        public int FailedCount { get; set; }
        public int NotExaminedCount { get; set; }
        public double PassRate { get; set; }

        public RoleAnalyticsDto PharmacistStats { get; set; } = new();
        public RoleAnalyticsDto AssistantStats { get; set; } = new();
        public RoleAnalyticsDto OtherRoleStats { get; set; } = new();

        public List<BranchAnalyticsDto> BranchStats { get; set; } = new();
        public List<MonthlyTrendDto> MonthlyTrends { get; set; } = new();
        public List<WaveSessionAttendanceDto> SessionAttendanceStats { get; set; } = new();
    }

    public class WaveSessionAttendanceDto
    {
        public int SessionId { get; set; }
        public string SessionName { get; set; } = "";
        public string SessionDate { get; set; } = "";
        public int TotalEnrolled { get; set; }
        public int PresentCount { get; set; }
        public int AbsentCount { get; set; }
        public double AttendanceRate { get; set; }
    }

    public class MonthlyTrendDto
    {
        public string MonthLabel { get; set; } = string.Empty;
        public int TotalTrainees { get; set; }
        public int CertifiedCount { get; set; }
        public int PassedNoCertCount { get; set; }
        public int FailedCount { get; set; }
        public double PassRate { get; set; }
    }

    public class RoleAnalyticsDto
    {
        public int Total { get; set; }
        public int Certified { get; set; }
        public int PassedNoCert { get; set; }
        public int Failed { get; set; }
        public int NotExamined { get; set; }
        public double PassRate { get; set; }
    }

    public class BranchAnalyticsDto
    {
        public string BranchName { get; set; } = "";
        public int Total { get; set; }
        public int Certified { get; set; }
        public int PassedNoCert { get; set; }
        public int Failed { get; set; }
        public int NotExamined { get; set; }
        public double PassRate { get; set; }
    }
}
