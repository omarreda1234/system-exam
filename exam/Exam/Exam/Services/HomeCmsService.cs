using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using Exam.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Exam.Services
{
    public interface IHomeCmsService
    {
        Task EnsureTablesCreatedAsync();
        Task<HomeCmsViewModel> GetHomeCmsDataAsync(bool activeOnly = true);
        Task<List<HomeSliderImage>> GetSliderImagesAsync(bool activeOnly = false);
        Task<bool> AddSliderImageAsync(IFormFile file, string title, string subtitle);
        Task<bool> DeleteSliderImageAsync(int id, string webRootPath);
        Task<bool> ToggleSliderImageAsync(int id);
        Task<List<HomeSection>> GetSectionsAsync(bool visibleOnly = false);
        Task<bool> SaveSectionAsync(HomeSection section, IFormFile imageFile = null, string webRootPath = null);
        Task<bool> DeleteSectionAsync(int id);
        Task<bool> ToggleSectionVisibilityAsync(int id);
        Task<List<HomeFacultyMember>> GetFacultyMembersAsync(bool activeOnly = false);
        Task<bool> SaveFacultyMemberAsync(HomeFacultyMember faculty, IFormFile imageFile = null, string webRootPath = null);
        Task<bool> DeleteFacultyMemberAsync(int id, string webRootPath = null);
        Task<bool> ToggleFacultyActiveAsync(int id);
        Task<(byte[]? Bytes, string ContentType)?> TryGetDbStoredImageByUrlAsync(string relativeUrl);
    }

    public class HomeCmsService : IHomeCmsService
    {
        private readonly string _connectionString;
        private readonly IWebHostEnvironment _env;
        private static readonly FileExtensionContentTypeProvider _contentTypeProvider = new();

        public HomeCmsService(IConfiguration configuration, IWebHostEnvironment env)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
            _env = env;
        }

        private string ResolveWebRootPath(string? explicitWebRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitWebRoot) && Directory.Exists(explicitWebRoot))
                return explicitWebRoot;
            if (!string.IsNullOrWhiteSpace(_env?.WebRootPath))
                return _env.WebRootPath;
            if (!string.IsNullOrWhiteSpace(_env?.ContentRootPath))
                return Path.Combine(_env.ContentRootPath, "wwwroot");
            return Path.Combine(AppContext.BaseDirectory, "wwwroot");
        }

        private static string GuessContentType(string fileName, string? fallback)
        {
            if (!string.IsNullOrWhiteSpace(fallback) && fallback.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return fallback;
            if (_contentTypeProvider.TryGetContentType(fileName, out var ct))
                return ct;
            var ext = (Path.GetExtension(fileName) ?? "").ToLowerInvariant();
            return ext switch
            {
                ".webp" => "image/webp",
                ".avif" => "image/avif",
                ".jfif" => "image/jpeg",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                ".gif" => "image/gif",
                _ => "image/jpeg"
            };
        }

        public async Task EnsureTablesCreatedAsync()
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();

            string sql = @"
            IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'HomeSliderImages')
            BEGIN
                CREATE TABLE dbo.HomeSliderImages (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    ImageUrl NVARCHAR(500) NOT NULL,
                    Title NVARCHAR(250) NULL,
                    Subtitle NVARCHAR(250) NULL,
                    DisplayOrder INT NOT NULL DEFAULT 0,
                    IsActive BIT NOT NULL DEFAULT 1,
                    CreatedAt DATETIME NOT NULL DEFAULT GETDATE(),
                    ImageData VARBINARY(MAX) NULL,
                    ImageContentType NVARCHAR(100) NULL
                );

                INSERT INTO dbo.HomeSliderImages (ImageUrl, Title, Subtitle, DisplayOrder, IsActive)
                VALUES 
                ('/images/LL.jpg', 'Digital Powerhouse', 'Eltarshoubi Academy', 1, 1),
                ('/images/slider2.png', 'Lab Research', 'Eltarshoubi Academy', 2, 1),
                ('/images/slider3.png', 'Team Collaboration', 'Eltarshoubi Academy', 3, 1);
            END;

            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeSliderImages') AND name = 'ImageData')
                ALTER TABLE dbo.HomeSliderImages ADD ImageData VARBINARY(MAX) NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeSliderImages') AND name = 'ImageContentType')
                ALTER TABLE dbo.HomeSliderImages ADD ImageContentType NVARCHAR(100) NULL;

            IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'HomeSections')
            BEGIN
                CREATE TABLE dbo.HomeSections (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    SectionKey NVARCHAR(100) NOT NULL,
                    Title NVARCHAR(250) NULL,
                    Subtitle NVARCHAR(250) NULL,
                    ContentHtml NVARCHAR(MAX) NULL,
                    Icon NVARCHAR(100) NULL,
                    ImageUrl NVARCHAR(500) NULL,
                    DisplayOrder INT NOT NULL DEFAULT 0,
                    IsVisible BIT NOT NULL DEFAULT 1,
                    ImageData VARBINARY(MAX) NULL,
                    ImageContentType NVARCHAR(100) NULL
                );

                INSERT INTO dbo.HomeSections (SectionKey, Title, Subtitle, ContentHtml, Icon, ImageUrl, DisplayOrder, IsVisible)
                VALUES
                ('story', 'Our Story', 'Knowledge into Performance', 'Eltarshoubi Training Academy began with a single vision: to bridge the gap between academic theory and clinical excellence. Today, we stand as a global beacon for pharmaceutical education, empowering thousands of clinicians through cutting-edge technology and evidence-based practice.', 'fas fa-history', '', 1, 1),
                ('story_badge', 'Established 2026 Founded In Mansoura', 'Founded in Cairo', '', 'fas fa-history', '', 2, 1),
                ('vision', 'Our Vision', 'Global Pioneer', 'To develop highly qualified pharmaceutical professionals who contribute to enhancing the quality of healthcare in Egypt.', 'fas fa-eye', '', 3, 1),
                ('mission', 'Our Mission', 'Innovation, Safety, Impact', 'Provide hands-on training in pharmaceutical and cosmeceutical formulations.||Enhance personal and soft skills essential for professional success.||Deliver specialized training in customer service, call center operations, and digital systems handling.||Offer continuous development programs for professionals to ensure sustained excellence.||Create summer training opportunities for pharmacy students to integrate them into real work environments.', 'fas fa-rocket', '', 4, 1),
                ('faculty', 'Meet Our Faculty', 'Empowering Pharmacists', 'We believe that building an integrated healthcare community starts with empowering pharmacists through knowledge, skills, and continuous development.', 'fas fa-user-graduate', '', 5, 1);
            END;

            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeSections') AND name = 'ImageData')
                ALTER TABLE dbo.HomeSections ADD ImageData VARBINARY(MAX) NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeSections') AND name = 'ImageContentType')
                ALTER TABLE dbo.HomeSections ADD ImageContentType NVARCHAR(100) NULL;

            IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'HomeFacultyMembers')
            BEGIN
                CREATE TABLE dbo.HomeFacultyMembers (
                    Id INT IDENTITY(1,1) PRIMARY KEY,
                    Name NVARCHAR(250) NOT NULL,
                    RoleTitle NVARCHAR(250) NULL,
                    Bio NVARCHAR(1000) NULL,
                    ImageUrl NVARCHAR(500) NULL,
                    DisplayOrder INT NOT NULL DEFAULT 0,
                    IsActive BIT NOT NULL DEFAULT 1,
                    CreatedAt DATETIME NOT NULL DEFAULT GETDATE(),
                    ImageData VARBINARY(MAX) NULL,
                    ImageContentType NVARCHAR(100) NULL
                );
            END;

            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeFacultyMembers') AND name = 'ImageData')
                ALTER TABLE dbo.HomeFacultyMembers ADD ImageData VARBINARY(MAX) NULL;
            IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.HomeFacultyMembers') AND name = 'ImageContentType')
                ALTER TABLE dbo.HomeFacultyMembers ADD ImageContentType NVARCHAR(100) NULL;

            IF EXISTS (SELECT * FROM dbo.HomeSections WHERE SectionKey = 'faculty' AND IsVisible = 0)
            BEGIN
                UPDATE dbo.HomeSections SET IsVisible = 1 WHERE SectionKey = 'faculty';
            END;
            ";

            await conn.ExecuteAsync(sql);

            // Rescue any slider/home files previously written under Windows Service working directory (e.g. C:\Windows\System32\wwwroot\uploads\home)
            try
            {
                string realUploads = Path.Combine(ResolveWebRootPath(), "uploads", "home");
                if (!Directory.Exists(realUploads)) Directory.CreateDirectory(realUploads);

                var candidateOldDirs = new[]
                {
                    Path.Combine(Environment.SystemDirectory, "wwwroot", "uploads", "home"),
                    Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "uploads", "home"),
                    Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads", "home")
                }.Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var oldDir in candidateOldDirs)
                {
                    if (string.Equals(oldDir, realUploads, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(oldDir))
                        continue;

                    foreach (var srcFile in Directory.GetFiles(oldDir))
                    {
                        string fileName = Path.GetFileName(srcFile);
                        string destFile = Path.Combine(realUploads, fileName);
                        if (!File.Exists(destFile))
                        {
                            File.Copy(srcFile, destFile, overwrite: false);
                        }

                        // Backfill DB ImageData if missing
                        byte[] bytes = await File.ReadAllBytesAsync(destFile);
                        string ct = GuessContentType(fileName, null);
                        string relUrl = $"/uploads/home/{fileName}";
                        await conn.ExecuteAsync(@"
                            UPDATE dbo.HomeSliderImages
                            SET ImageData = ISNULL(ImageData, @Data),
                                ImageContentType = ISNULL(ImageContentType, @Ct)
                            WHERE ImageUrl = @Url",
                            new { Data = bytes, Ct = ct, Url = relUrl });
                    }
                }
            }
            catch
            {
                // Ignore permission errors on System32 if none exist
            }
        }

        public async Task<HomeCmsViewModel> GetHomeCmsDataAsync(bool activeOnly = true)
        {
            await EnsureTablesCreatedAsync();
            using var conn = new SqlConnection(_connectionString);

            var model = new HomeCmsViewModel();

            string sliderSql = activeOnly
                ? "SELECT Id, ImageUrl, Title, Subtitle, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeSliderImages WHERE IsActive = 1 ORDER BY DisplayOrder ASC, Id ASC"
                : "SELECT Id, ImageUrl, Title, Subtitle, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeSliderImages ORDER BY DisplayOrder ASC, Id ASC";
            model.SliderImages = (await conn.QueryAsync<HomeSliderImage>(sliderSql)).ToList();

            string sectionSql = "SELECT Id, SectionKey, Title, Subtitle, ContentHtml, Icon, ImageUrl, DisplayOrder, IsVisible FROM dbo.HomeSections ORDER BY DisplayOrder ASC, Id ASC";
            var sections = (await conn.QueryAsync<HomeSection>(sectionSql)).ToList();

            var predefinedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "story", "story_badge", "vision", "mission", "faculty" };

            foreach (var sec in sections)
            {
                if (!string.IsNullOrEmpty(sec.SectionKey) && predefinedKeys.Contains(sec.SectionKey))
                {
                    if (!model.Sections.ContainsKey(sec.SectionKey))
                    {
                        model.Sections[sec.SectionKey] = sec;
                    }
                }
                else
                {
                    if (!activeOnly || sec.IsVisible)
                    {
                        model.CustomSections.Add(sec);
                    }
                }
            }

            string facultySql = activeOnly
                ? "SELECT Id, Name, RoleTitle, Bio, ImageUrl, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeFacultyMembers WHERE IsActive = 1 ORDER BY DisplayOrder ASC, Id ASC"
                : "SELECT Id, Name, RoleTitle, Bio, ImageUrl, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeFacultyMembers ORDER BY DisplayOrder ASC, Id ASC";
            model.FacultyMembers = (await conn.QueryAsync<HomeFacultyMember>(facultySql)).ToList();

            return model;
        }

        public async Task<List<HomeSliderImage>> GetSliderImagesAsync(bool activeOnly = false)
        {
            await EnsureTablesCreatedAsync();
            using var conn = new SqlConnection(_connectionString);
            string sql = activeOnly
                ? "SELECT Id, ImageUrl, Title, Subtitle, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeSliderImages WHERE IsActive = 1 ORDER BY DisplayOrder ASC, Id ASC"
                : "SELECT Id, ImageUrl, Title, Subtitle, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeSliderImages ORDER BY DisplayOrder ASC, Id ASC";
            return (await conn.QueryAsync<HomeSliderImage>(sql)).ToList();
        }

        public async Task<bool> AddSliderImageAsync(IFormFile file, string title, string subtitle)
        {
            if (file == null || file.Length == 0) return false;
            await EnsureTablesCreatedAsync();

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            byte[] fileBytes = ms.ToArray();
            string contentType = GuessContentType(file.FileName, file.ContentType);

            string rootPath = ResolveWebRootPath();
            string uploadsFolder = Path.Combine(rootPath, "uploads", "home");
            if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

            string fileExt = Path.GetExtension(file.FileName);
            if (string.IsNullOrWhiteSpace(fileExt)) fileExt = ".jpg";
            string uniqueFileName = $"slider_{Guid.NewGuid():N}{fileExt}";
            string filePath = Path.Combine(uploadsFolder, uniqueFileName);

            await File.WriteAllBytesAsync(filePath, fileBytes);

            string relativeUrl = $"/uploads/home/{uniqueFileName}";

            using var conn = new SqlConnection(_connectionString);
            int maxOrder = await conn.ExecuteScalarAsync<int>("SELECT ISNULL(MAX(DisplayOrder), 0) FROM dbo.HomeSliderImages");

            string sql = @"
                INSERT INTO dbo.HomeSliderImages (ImageUrl, Title, Subtitle, DisplayOrder, IsActive, CreatedAt, ImageData, ImageContentType)
                VALUES (@ImageUrl, @Title, @Subtitle, @DisplayOrder, 1, GETDATE(), @ImageData, @ImageContentType)";

            int rows = await conn.ExecuteAsync(sql, new
            {
                ImageUrl = relativeUrl,
                Title = title ?? "",
                Subtitle = subtitle ?? "Eltarshoubi Academy",
                DisplayOrder = maxOrder + 1,
                ImageData = fileBytes,
                ImageContentType = contentType
            });
            return rows > 0;
        }

        public async Task<bool> DeleteSliderImageAsync(int id, string webRootPath)
        {
            using var conn = new SqlConnection(_connectionString);
            var item = await conn.QueryFirstOrDefaultAsync<HomeSliderImage>(
                "SELECT Id, ImageUrl FROM dbo.HomeSliderImages WHERE Id = @Id", new { Id = id });
            if (item == null) return false;

            string rootPath = ResolveWebRootPath(webRootPath);
            if (!string.IsNullOrEmpty(item.ImageUrl) && item.ImageUrl.StartsWith("/uploads/"))
            {
                string fullPath = Path.Combine(rootPath, item.ImageUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullPath))
                {
                    try { File.Delete(fullPath); } catch { }
                }
            }

            int rows = await conn.ExecuteAsync("DELETE FROM dbo.HomeSliderImages WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<bool> ToggleSliderImageAsync(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            int rows = await conn.ExecuteAsync("UPDATE dbo.HomeSliderImages SET IsActive = CASE WHEN IsActive = 1 THEN 0 ELSE 1 END WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<List<HomeSection>> GetSectionsAsync(bool visibleOnly = false)
        {
            await EnsureTablesCreatedAsync();
            using var conn = new SqlConnection(_connectionString);
            string sql = visibleOnly
                ? "SELECT Id, SectionKey, Title, Subtitle, ContentHtml, Icon, ImageUrl, DisplayOrder, IsVisible FROM dbo.HomeSections WHERE IsVisible = 1 ORDER BY DisplayOrder ASC, Id ASC"
                : "SELECT Id, SectionKey, Title, Subtitle, ContentHtml, Icon, ImageUrl, DisplayOrder, IsVisible FROM dbo.HomeSections ORDER BY DisplayOrder ASC, Id ASC";
            return (await conn.QueryAsync<HomeSection>(sql)).ToList();
        }

        public async Task<bool> SaveSectionAsync(HomeSection section, IFormFile imageFile = null, string webRootPath = null)
        {
            await EnsureTablesCreatedAsync();

            string rootPath = ResolveWebRootPath(webRootPath);
            byte[]? fileBytes = null;
            string? contentType = null;

            if (imageFile != null && imageFile.Length > 0)
            {
                using var ms = new MemoryStream();
                await imageFile.CopyToAsync(ms);
                fileBytes = ms.ToArray();
                contentType = GuessContentType(imageFile.FileName, imageFile.ContentType);

                string uploadsFolder = Path.Combine(rootPath, "uploads", "home");
                if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

                string fileExt = Path.GetExtension(imageFile.FileName);
                if (string.IsNullOrWhiteSpace(fileExt)) fileExt = ".jpg";
                string uniqueFileName = $"sec_{Guid.NewGuid():N}{fileExt}";
                string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                await File.WriteAllBytesAsync(filePath, fileBytes);
                section.ImageUrl = $"/uploads/home/{uniqueFileName}";
            }

            using var conn = new SqlConnection(_connectionString);

            if (section.Id > 0)
            {
                string updateSql = @"
                    UPDATE dbo.HomeSections 
                    SET Title = @Title, Subtitle = @Subtitle, ContentHtml = @ContentHtml, 
                        Icon = @Icon, ImageUrl = ISNULL(NULLIF(@ImageUrl, ''), ImageUrl), IsVisible = @IsVisible,
                        ImageData = CASE WHEN @HasNewImage = 1 THEN @ImageData ELSE ImageData END,
                        ImageContentType = CASE WHEN @HasNewImage = 1 THEN @ImageContentType ELSE ImageContentType END
                    WHERE Id = @Id";
                return (await conn.ExecuteAsync(updateSql, new
                {
                    section.Id,
                    section.Title,
                    section.Subtitle,
                    section.ContentHtml,
                    section.Icon,
                    section.ImageUrl,
                    section.IsVisible,
                    HasNewImage = fileBytes != null ? 1 : 0,
                    ImageData = fileBytes,
                    ImageContentType = contentType
                })) > 0;
            }
            else
            {
                int maxOrder = await conn.ExecuteScalarAsync<int>("SELECT ISNULL(MAX(DisplayOrder), 0) FROM dbo.HomeSections");
                section.DisplayOrder = maxOrder + 1;
                if (string.IsNullOrEmpty(section.SectionKey)) section.SectionKey = $"custom_{Guid.NewGuid():N}";

                string insertSql = @"
                    INSERT INTO dbo.HomeSections (SectionKey, Title, Subtitle, ContentHtml, Icon, ImageUrl, DisplayOrder, IsVisible, ImageData, ImageContentType)
                    VALUES (@SectionKey, @Title, @Subtitle, @ContentHtml, @Icon, @ImageUrl, @DisplayOrder, @IsVisible, @ImageData, @ImageContentType)";
                return (await conn.ExecuteAsync(insertSql, new
                {
                    section.SectionKey,
                    section.Title,
                    section.Subtitle,
                    section.ContentHtml,
                    section.Icon,
                    section.ImageUrl,
                    section.DisplayOrder,
                    section.IsVisible,
                    ImageData = fileBytes,
                    ImageContentType = contentType
                })) > 0;
            }
        }

        public async Task<bool> DeleteSectionAsync(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            int rows = await conn.ExecuteAsync("DELETE FROM dbo.HomeSections WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<bool> ToggleSectionVisibilityAsync(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            int rows = await conn.ExecuteAsync("UPDATE dbo.HomeSections SET IsVisible = CASE WHEN IsVisible = 1 THEN 0 ELSE 1 END WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<List<HomeFacultyMember>> GetFacultyMembersAsync(bool activeOnly = false)
        {
            await EnsureTablesCreatedAsync();
            using var conn = new SqlConnection(_connectionString);
            string sql = activeOnly
                ? "SELECT Id, Name, RoleTitle, Bio, ImageUrl, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeFacultyMembers WHERE IsActive = 1 ORDER BY DisplayOrder ASC, Id ASC"
                : "SELECT Id, Name, RoleTitle, Bio, ImageUrl, DisplayOrder, IsActive, CreatedAt FROM dbo.HomeFacultyMembers ORDER BY DisplayOrder ASC, Id ASC";
            return (await conn.QueryAsync<HomeFacultyMember>(sql)).ToList();
        }

        public async Task<bool> SaveFacultyMemberAsync(HomeFacultyMember faculty, IFormFile imageFile = null, string webRootPath = null)
        {
            await EnsureTablesCreatedAsync();

            string rootPath = ResolveWebRootPath(webRootPath);
            byte[]? fileBytes = null;
            string? contentType = null;

            if (imageFile != null && imageFile.Length > 0)
            {
                using var ms = new MemoryStream();
                await imageFile.CopyToAsync(ms);
                fileBytes = ms.ToArray();
                contentType = GuessContentType(imageFile.FileName, imageFile.ContentType);

                string uploadsFolder = Path.Combine(rootPath, "uploads", "home");
                if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

                string fileExt = Path.GetExtension(imageFile.FileName);
                if (string.IsNullOrWhiteSpace(fileExt)) fileExt = ".jpg";
                string uniqueFileName = $"faculty_{Guid.NewGuid():N}{fileExt}";
                string filePath = Path.Combine(uploadsFolder, uniqueFileName);

                await File.WriteAllBytesAsync(filePath, fileBytes);
                faculty.ImageUrl = $"/uploads/home/{uniqueFileName}";
            }

            using var conn = new SqlConnection(_connectionString);

            if (faculty.Id > 0)
            {
                string updateSql = @"
                    UPDATE dbo.HomeFacultyMembers 
                    SET Name = @Name, RoleTitle = @RoleTitle, Bio = @Bio, 
                        ImageUrl = ISNULL(NULLIF(@ImageUrl, ''), ImageUrl), IsActive = @IsActive,
                        ImageData = CASE WHEN @HasNewImage = 1 THEN @ImageData ELSE ImageData END,
                        ImageContentType = CASE WHEN @HasNewImage = 1 THEN @ImageContentType ELSE ImageContentType END
                    WHERE Id = @Id";
                return (await conn.ExecuteAsync(updateSql, new
                {
                    faculty.Id,
                    faculty.Name,
                    faculty.RoleTitle,
                    faculty.Bio,
                    faculty.ImageUrl,
                    faculty.IsActive,
                    HasNewImage = fileBytes != null ? 1 : 0,
                    ImageData = fileBytes,
                    ImageContentType = contentType
                })) > 0;
            }
            else
            {
                int maxOrder = await conn.ExecuteScalarAsync<int>("SELECT ISNULL(MAX(DisplayOrder), 0) FROM dbo.HomeFacultyMembers");
                faculty.DisplayOrder = maxOrder + 1;

                string insertSql = @"
                    INSERT INTO dbo.HomeFacultyMembers (Name, RoleTitle, Bio, ImageUrl, DisplayOrder, IsActive, CreatedAt, ImageData, ImageContentType)
                    VALUES (@Name, @RoleTitle, @Bio, @ImageUrl, @DisplayOrder, @IsActive, GETDATE(), @ImageData, @ImageContentType)";
                return (await conn.ExecuteAsync(insertSql, new
                {
                    faculty.Name,
                    faculty.RoleTitle,
                    faculty.Bio,
                    faculty.ImageUrl,
                    faculty.DisplayOrder,
                    faculty.IsActive,
                    ImageData = fileBytes,
                    ImageContentType = contentType
                })) > 0;
            }
        }

        public async Task<bool> DeleteFacultyMemberAsync(int id, string webRootPath = null)
        {
            using var conn = new SqlConnection(_connectionString);
            var item = await conn.QueryFirstOrDefaultAsync<HomeFacultyMember>(
                "SELECT Id, ImageUrl FROM dbo.HomeFacultyMembers WHERE Id = @Id", new { Id = id });
            if (item == null) return false;

            string rootPath = ResolveWebRootPath(webRootPath);
            if (!string.IsNullOrEmpty(item.ImageUrl) && item.ImageUrl.StartsWith("/uploads/"))
            {
                string fullPath = Path.Combine(rootPath, item.ImageUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullPath))
                {
                    try { File.Delete(fullPath); } catch { }
                }
            }

            int rows = await conn.ExecuteAsync("DELETE FROM dbo.HomeFacultyMembers WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<bool> ToggleFacultyActiveAsync(int id)
        {
            using var conn = new SqlConnection(_connectionString);
            int rows = await conn.ExecuteAsync("UPDATE dbo.HomeFacultyMembers SET IsActive = CASE WHEN IsActive = 1 THEN 0 ELSE 1 END WHERE Id = @Id", new { Id = id });
            return rows > 0;
        }

        public async Task<(byte[]? Bytes, string ContentType)?> TryGetDbStoredImageByUrlAsync(string relativeUrl)
        {
            if (string.IsNullOrWhiteSpace(relativeUrl)) return null;
            using var conn = new SqlConnection(_connectionString);

            var row = await conn.QueryFirstOrDefaultAsync<dynamic>(@"
                SELECT TOP 1 ImageData, ImageContentType FROM dbo.HomeSliderImages WITH (NOLOCK) WHERE ImageUrl = @Url AND ImageData IS NOT NULL
                UNION ALL
                SELECT TOP 1 ImageData, ImageContentType FROM dbo.HomeSections WITH (NOLOCK) WHERE ImageUrl = @Url AND ImageData IS NOT NULL
                UNION ALL
                SELECT TOP 1 ImageData, ImageContentType FROM dbo.HomeFacultyMembers WITH (NOLOCK) WHERE ImageUrl = @Url AND ImageData IS NOT NULL",
                new { Url = relativeUrl });

            if (row?.ImageData is byte[] bytes && bytes.Length > 0)
            {
                string ct = GuessContentType(relativeUrl, (string?)row.ImageContentType);
                try
                {
                    string rootPath = ResolveWebRootPath();
                    string diskPath = Path.Combine(rootPath, relativeUrl.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    string? dir = Path.GetDirectoryName(diskPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    if (!File.Exists(diskPath)) await File.WriteAllBytesAsync(diskPath, bytes);
                }
                catch { }
                return (bytes, ct);
            }

            return null;
        }
    }
}
