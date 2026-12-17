using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Exam.Services
{
    public class SidebarMenuItemDefinition
    {
        public string Key { get; set; } = "";
        public string GroupKey { get; set; } = "";
        public bool IsGroupHeader { get; set; }
        public string IconClass { get; set; } = "";
        public string DefaultLabelEn { get; set; } = "";
        public string DefaultLabelAr { get; set; } = "";
        public int SortOrder { get; set; }
    }

    public class SidebarMenuItemViewModel
    {
        public string Key { get; set; } = "";
        public string GroupKey { get; set; } = "";
        public bool IsGroupHeader { get; set; }
        public string IconClass { get; set; } = "";
        public string DefaultLabelEn { get; set; } = "";
        public string DefaultLabelAr { get; set; } = "";
        public string? CustomLabelEn { get; set; }
        public string? CustomLabelAr { get; set; }
        public string ResolvedLabelEn { get; set; } = "";
        public string ResolvedLabelAr { get; set; } = "";
        public bool IsCustomized { get; set; }
    }

    public interface ISidebarMenuService
    {
        IReadOnlyList<SidebarMenuItemDefinition> GetDefinitions();
        (string LabelEn, string LabelAr, bool IsCustomized) GetResolvedLabels(string key, string fallbackEn = "");
        Task<List<SidebarMenuItemViewModel>> GetAllItemsForAdminAsync();
        Task SaveCustomLabelsAsync(IEnumerable<SidebarLabelUpdateItem> updates, string updatedBy);
        Task ResetLabelsAsync(string? key = null);
    }

    public class SidebarLabelUpdateItem
    {
        public string Key { get; set; } = "";
        public string? CustomLabelEn { get; set; }
        public string? CustomLabelAr { get; set; }
    }

    public class SidebarMenuService : ISidebarMenuService
    {
        private readonly string _connectionString;
        private readonly object _cacheLock = new();
        private Dictionary<string, (string? En, string? Ar)>? _cachedCustomLabels;
        private DateTime _cacheExpiresAt = DateTime.MinValue;
        private bool _tableEnsured;

        private static readonly List<SidebarMenuItemDefinition> _definitions = new()
        {
            // 1. Dashboard & Settings
            new() { Key = "group_dashboard", GroupKey = "group_dashboard", IsGroupHeader = true, IconClass = "fas fa-sliders-h text-brand-500", DefaultLabelEn = "Dashboard & Settings", DefaultLabelAr = "الرئيسية والإعدادات", SortOrder = 100 },
            new() { Key = "item_dashboard_home", GroupKey = "group_dashboard", IconClass = "fas fa-chart-line", DefaultLabelEn = "Dashboard Home", DefaultLabelAr = "ملخص النظام", SortOrder = 101 },
            new() { Key = "item_home_cms", GroupKey = "group_dashboard", IconClass = "fas fa-home", DefaultLabelEn = "Home Page Content", DefaultLabelAr = "إدارة الصفحة الرئيسية", SortOrder = 102 },
            new() { Key = "item_change_requests", GroupKey = "group_dashboard", IconClass = "fas fa-headset text-indigo-500", DefaultLabelEn = "Change Requests (CR)", DefaultLabelAr = "طلبات التعديل (CR)", SortOrder = 103 },
            new() { Key = "item_roles", GroupKey = "group_dashboard", IconClass = "fas fa-shield-alt", DefaultLabelEn = "Roles", DefaultLabelAr = "الأدوار الوظيفية", SortOrder = 104 },
            new() { Key = "item_permissions", GroupKey = "group_dashboard", IconClass = "fas fa-user-shield", DefaultLabelEn = "Permissions", DefaultLabelAr = "صلاحيات الأدوار", SortOrder = 105 },
            new() { Key = "item_sidebar_settings", GroupKey = "group_dashboard", IconClass = "fas fa-pen-ruler text-emerald-500", DefaultLabelEn = "Sidebar Menu Names", DefaultLabelAr = "تخصيص أسماء القوائم", SortOrder = 106 },

            // 2. Company Structure
            new() { Key = "group_org", GroupKey = "group_org", IsGroupHeader = true, IconClass = "fas fa-sitemap text-emerald-500", DefaultLabelEn = "Company Structure", DefaultLabelAr = "الهيكل التنظيمي", SortOrder = 200 },
            new() { Key = "item_companies", GroupKey = "group_org", IconClass = "fas fa-building", DefaultLabelEn = "Companies", DefaultLabelAr = "الشركات", SortOrder = 201 },
            new() { Key = "item_branches", GroupKey = "group_org", IconClass = "fas fa-code-branch", DefaultLabelEn = "Branches", DefaultLabelAr = "الفروع", SortOrder = 202 },
            new() { Key = "item_branch_supervisors", GroupKey = "group_org", IconClass = "fas fa-user-shield", DefaultLabelEn = "Branch Supervisors", DefaultLabelAr = "مشرفي الفروع", SortOrder = 203 },
            new() { Key = "item_shifts", GroupKey = "group_org", IconClass = "fas fa-business-time", DefaultLabelEn = "Work Shifts", DefaultLabelAr = "الشيفتات", SortOrder = 204 },
            new() { Key = "item_departments", GroupKey = "group_org", IconClass = "fas fa-tags", DefaultLabelEn = "Departments", DefaultLabelAr = "الأقسام", SortOrder = 205 },

            // 3. Employees & Trainees
            new() { Key = "group_personnel", GroupKey = "group_personnel", IsGroupHeader = true, IconClass = "fas fa-user-graduate text-amber-500", DefaultLabelEn = "Employees & Trainees", DefaultLabelAr = "الموظفون والمتدربون", SortOrder = 300 },
            new() { Key = "item_personnel_registry", GroupKey = "group_personnel", IconClass = "fas fa-users", DefaultLabelEn = "Employees", DefaultLabelAr = "سجل الموظفين", SortOrder = 301 },
            new() { Key = "item_trainee_profile", GroupKey = "group_personnel", IconClass = "fas fa-id-card-clip", DefaultLabelEn = "Trainee 360° Profile", DefaultLabelAr = "ملف المتدرب", SortOrder = 302 },
            new() { Key = "item_new_come", GroupKey = "group_personnel", IconClass = "fas fa-user-clock", DefaultLabelEn = "New Come", DefaultLabelAr = "طلبات التسجيل الجديدة", SortOrder = 303 },
            new() { Key = "item_deactivated", GroupKey = "group_personnel", IconClass = "fas fa-user-slash", DefaultLabelEn = "Deactivated", DefaultLabelAr = "الحسابات الموقوفة", SortOrder = 304 },

            // 4. Course & Curriculum
            new() { Key = "group_course", GroupKey = "group_course", IsGroupHeader = true, IconClass = "fas fa-book-open text-cyan-500", DefaultLabelEn = "Course & Curriculum", DefaultLabelAr = "المحتوى والمناهج", SortOrder = 400 },
            new() { Key = "item_courses", GroupKey = "group_course", IconClass = "fas fa-sitemap", DefaultLabelEn = "Courses", DefaultLabelAr = "هيكل الكورسات", SortOrder = 401 },
            new() { Key = "item_items", GroupKey = "group_course", IconClass = "fas fa-boxes", DefaultLabelEn = "Items", DefaultLabelAr = "إدارة الأصناف", SortOrder = 402 },
            new() { Key = "item_skill_tracks", GroupKey = "group_course", IconClass = "fas fa-users-cog", DefaultLabelEn = "Skill Tracks", DefaultLabelAr = "مسارات المهارات", SortOrder = 403 },

            // 5. Exam & Assessment
            new() { Key = "group_exam", GroupKey = "group_exam", IsGroupHeader = true, IconClass = "fas fa-file-signature text-violet-500", DefaultLabelEn = "Exam & Assessment", DefaultLabelAr = "الامتحانات والتقييم", SortOrder = 500 },
            new() { Key = "item_question_categories", GroupKey = "group_exam", IconClass = "fas fa-tags", DefaultLabelEn = "Question Categories", DefaultLabelAr = "تصنيفات الأسئلة", SortOrder = 501 },
            new() { Key = "item_exam_types", GroupKey = "group_exam", IconClass = "fas fa-layer-group", DefaultLabelEn = "Exam Types", DefaultLabelAr = "أنواع الامتحانات", SortOrder = 502 },
            new() { Key = "item_weekly_exams", GroupKey = "group_exam", IconClass = "fas fa-calendar-week", DefaultLabelEn = "Weekly Exams", DefaultLabelAr = "الامتحانات الأسبوعية", SortOrder = 503 },
            new() { Key = "item_wave_exams", GroupKey = "group_exam", IconClass = "fas fa-water", DefaultLabelEn = "Wave Exams", DefaultLabelAr = "امتحانات الويفات", SortOrder = 504 },
            new() { Key = "item_all_exams", GroupKey = "group_exam", IconClass = "fas fa-cubes", DefaultLabelEn = "All Exams", DefaultLabelAr = "كل الامتحانات", SortOrder = 505 },
            new() { Key = "item_exam_instructions", GroupKey = "group_exam", IconClass = "fas fa-info-circle", DefaultLabelEn = "Exam Instructions", DefaultLabelAr = "تعليمات الامتحان", SortOrder = 506 },

            // 6. Wave Operations
            new() { Key = "group_waves", GroupKey = "group_waves", IsGroupHeader = true, IconClass = "fas fa-water text-rose-500", DefaultLabelEn = "Wave Management", DefaultLabelAr = "إدارة الويفات", SortOrder = 600 },
            new() { Key = "item_waves", GroupKey = "group_waves", IconClass = "fas fa-water", DefaultLabelEn = "Waves", DefaultLabelAr = "دورات الويف", SortOrder = 601 },
            new() { Key = "item_smart_wave_planner", GroupKey = "group_waves", IconClass = "fas fa-wand-magic-sparkles text-amber-500", DefaultLabelEn = "Smart Wave Planner", DefaultLabelAr = "مخطط الويف الذكي", SortOrder = 602 },
            new() { Key = "item_wave_assignments", GroupKey = "group_waves", IconClass = "fas fa-tasks", DefaultLabelEn = "Wave Assignments", DefaultLabelAr = "تكليفات الويف", SortOrder = 603 },
            new() { Key = "item_wave_quizzes", GroupKey = "group_waves", IconClass = "fas fa-spell-check text-purple-500", DefaultLabelEn = "Wave Quizzes", DefaultLabelAr = "كويزات الويف", SortOrder = 604 },
            new() { Key = "item_curriculum_flow", GroupKey = "group_waves", IconClass = "fas fa-project-diagram text-indigo-500", DefaultLabelEn = "Course Plan", DefaultLabelAr = "خطة المنهج", SortOrder = 605 },
            new() { Key = "item_live_monitor", GroupKey = "group_waves", IconClass = "fas fa-broadcast-tower", DefaultLabelEn = "Live Monitor", DefaultLabelAr = "المتابعة المباشرة", SortOrder = 606 },
            new() { Key = "item_nomination_history", GroupKey = "group_waves", IconClass = "fas fa-history text-indigo-500", DefaultLabelEn = "Nomination History", DefaultLabelAr = "سجل الترشيحات", SortOrder = 607 },

            // 7. Results & Reports
            new() { Key = "group_analytics", GroupKey = "group_analytics", IsGroupHeader = true, IconClass = "fas fa-chart-pie text-blue-500", DefaultLabelEn = "Results & Reports", DefaultLabelAr = "النتائج والتقارير", SortOrder = 700 },
            new() { Key = "item_weekly_analytics", GroupKey = "group_analytics", IconClass = "fas fa-calendar-week", DefaultLabelEn = "Weekly Analytics", DefaultLabelAr = "نتائج الويكلي", SortOrder = 701 },
            new() { Key = "item_wave_analytics", GroupKey = "group_analytics", IconClass = "fas fa-water", DefaultLabelEn = "Wave Analytics", DefaultLabelAr = "نتائج الويفات", SortOrder = 702 },
            new() { Key = "item_general_analytics", GroupKey = "group_analytics", IconClass = "fas fa-globe", DefaultLabelEn = "General Analytics", DefaultLabelAr = "التحليلات العامة", SortOrder = 703 },
            new() { Key = "item_wave_certificates", GroupKey = "group_analytics", IconClass = "fas fa-certificate", DefaultLabelEn = "Wave Results & Certificates", DefaultLabelAr = "نتائج وشهادات الويف", SortOrder = 704 },
            new() { Key = "item_attendance_trends", GroupKey = "group_analytics", IconClass = "fas fa-calendar-check", DefaultLabelEn = "Attendance Trends", DefaultLabelAr = "إحصائيات الحضور", SortOrder = 705 },

            // 8. Training & Programs
            new() { Key = "group_training_programs", GroupKey = "group_training_programs", IsGroupHeader = true, IconClass = "fas fa-graduation-cap text-teal-500", DefaultLabelEn = "Training & Programs", DefaultLabelAr = "التدريب والبرامج", SortOrder = 800 },
            new() { Key = "item_program_dash", GroupKey = "group_training_programs", IconClass = "fas fa-project-diagram text-teal-500", DefaultLabelEn = "Program Dash", DefaultLabelAr = "لوحة البرنامج", SortOrder = 801 },
            new() { Key = "item_my_exams", GroupKey = "group_training_programs", IconClass = "fas fa-file-signature text-indigo-500", DefaultLabelEn = "My Exams", DefaultLabelAr = "امتحاناتي", SortOrder = 802 },
            new() { Key = "item_my_assignments", GroupKey = "group_training_programs", IconClass = "fas fa-tasks text-amber-500", DefaultLabelEn = "My Assignments", DefaultLabelAr = "تكليفاتي", SortOrder = 803 }
        };

        private static readonly Dictionary<string, SidebarMenuItemDefinition> _defByKey =
            _definitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

        public SidebarMenuService(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        public IReadOnlyList<SidebarMenuItemDefinition> GetDefinitions() => _definitions;

        private async Task EnsureTableAsync(SqlConnection conn)
        {
            if (_tableEnsured) return;
            await conn.ExecuteAsync(@"
                IF OBJECT_ID('dbo.SidebarMenuCustomLabels', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.SidebarMenuCustomLabels (
                        NavKey NVARCHAR(100) NOT NULL PRIMARY KEY,
                        CustomLabelEn NVARCHAR(200) NULL,
                        CustomLabelAr NVARCHAR(200) NULL,
                        UpdatedAt DATETIME NOT NULL DEFAULT GETDATE(),
                        UpdatedBy NVARCHAR(256) NULL
                    );
                END");
            _tableEnsured = true;
        }

        private Dictionary<string, (string? En, string? Ar)> GetCachedMap()
        {
            if (_cachedCustomLabels != null && DateTime.UtcNow < _cacheExpiresAt)
            {
                return _cachedCustomLabels;
            }

            lock (_cacheLock)
            {
                if (_cachedCustomLabels != null && DateTime.UtcNow < _cacheExpiresAt)
                {
                    return _cachedCustomLabels;
                }

                var dict = new Dictionary<string, (string? En, string? Ar)>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (!string.IsNullOrWhiteSpace(_connectionString))
                    {
                        using var conn = new SqlConnection(_connectionString);
                        conn.Open();
                        if (!_tableEnsured)
                        {
                            conn.Execute(@"
                                IF OBJECT_ID('dbo.SidebarMenuCustomLabels', 'U') IS NULL
                                BEGIN
                                    CREATE TABLE dbo.SidebarMenuCustomLabels (
                                        NavKey NVARCHAR(100) NOT NULL PRIMARY KEY,
                                        CustomLabelEn NVARCHAR(200) NULL,
                                        CustomLabelAr NVARCHAR(200) NULL,
                                        UpdatedAt DATETIME NOT NULL DEFAULT GETDATE(),
                                        UpdatedBy NVARCHAR(256) NULL
                                    );
                                END");
                            _tableEnsured = true;
                        }

                        var rows = conn.Query<dynamic>("SELECT NavKey, CustomLabelEn, CustomLabelAr FROM dbo.SidebarMenuCustomLabels WITH (NOLOCK)");
                        foreach (var r in rows)
                        {
                            string k = (string)(r.NavKey ?? "");
                            string? cEn = string.IsNullOrWhiteSpace((string?)r.CustomLabelEn) ? null : ((string)r.CustomLabelEn).Trim();
                            string? cAr = string.IsNullOrWhiteSpace((string?)r.CustomLabelAr) ? null : ((string)r.CustomLabelAr).Trim();
                            if (!string.IsNullOrEmpty(k) && (cEn != null || cAr != null))
                            {
                                dict[k] = (cEn, cAr);
                            }
                        }
                    }
                }
                catch
                {
                    // Fallback gracefully to defaults if DB temporarily unavailable
                }

                _cachedCustomLabels = dict;
                _cacheExpiresAt = DateTime.UtcNow.AddSeconds(60);
                return _cachedCustomLabels;
            }
        }

        private void InvalidateCache()
        {
            lock (_cacheLock)
            {
                _cachedCustomLabels = null;
                _cacheExpiresAt = DateTime.MinValue;
            }
        }

        public (string LabelEn, string LabelAr, bool IsCustomized) GetResolvedLabels(string key, string fallbackEn = "")
        {
            _defByKey.TryGetValue(key ?? "", out var def);
            string defEn = def?.DefaultLabelEn ?? (string.IsNullOrWhiteSpace(fallbackEn) ? key : fallbackEn);
            string defAr = def?.DefaultLabelAr ?? defEn;

            var map = GetCachedMap();
            if (!string.IsNullOrEmpty(key) && map.TryGetValue(key, out var custom))
            {
                string resolvedEn = !string.IsNullOrWhiteSpace(custom.En)
                    ? custom.En!
                    : (!string.IsNullOrWhiteSpace(custom.Ar) ? custom.Ar! : defEn);
                string resolvedAr = !string.IsNullOrWhiteSpace(custom.Ar)
                    ? custom.Ar!
                    : (!string.IsNullOrWhiteSpace(custom.En) ? custom.En! : defAr);
                return (resolvedEn, resolvedAr, true);
            }

            return (defEn, defAr, false);
        }

        public async Task<List<SidebarMenuItemViewModel>> GetAllItemsForAdminAsync()
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTableAsync(conn);
            InvalidateCache();
            var map = GetCachedMap();

            return _definitions
                .OrderBy(d => d.SortOrder)
                .Select(d =>
                {
                    map.TryGetValue(d.Key, out var custom);
                    var (resEn, resAr, isCust) = GetResolvedLabels(d.Key, d.DefaultLabelEn);
                    return new SidebarMenuItemViewModel
                    {
                        Key = d.Key,
                        GroupKey = d.GroupKey,
                        IsGroupHeader = d.IsGroupHeader,
                        IconClass = d.IconClass,
                        DefaultLabelEn = d.DefaultLabelEn,
                        DefaultLabelAr = d.DefaultLabelAr,
                        CustomLabelEn = custom.En,
                        CustomLabelAr = custom.Ar,
                        ResolvedLabelEn = resEn,
                        ResolvedLabelAr = resAr,
                        IsCustomized = isCust
                    };
                })
                .ToList();
        }

        public async Task SaveCustomLabelsAsync(IEnumerable<SidebarLabelUpdateItem> updates, string updatedBy)
        {
            if (updates == null) return;

            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTableAsync(conn);
            using var tx = conn.BeginTransaction();

            foreach (var item in updates)
            {
                if (string.IsNullOrWhiteSpace(item.Key) || !_defByKey.TryGetValue(item.Key.Trim(), out var def))
                    continue;

                string k = def.Key;
                string? en = string.IsNullOrWhiteSpace(item.CustomLabelEn) ? null : item.CustomLabelEn.Trim();
                string? ar = string.IsNullOrWhiteSpace(item.CustomLabelAr) ? null : item.CustomLabelAr.Trim();

                // If identical to default, treat as uncustomized
                if (en != null && string.Equals(en, def.DefaultLabelEn, StringComparison.Ordinal))
                    en = null;
                if (ar != null && string.Equals(ar, def.DefaultLabelAr, StringComparison.Ordinal))
                    ar = null;

                if (en == null && ar == null)
                {
                    await conn.ExecuteAsync("DELETE FROM dbo.SidebarMenuCustomLabels WHERE NavKey = @NavKey", new { NavKey = k }, tx);
                }
                else
                {
                    await conn.ExecuteAsync(@"
                        IF EXISTS (SELECT 1 FROM dbo.SidebarMenuCustomLabels WHERE NavKey = @NavKey)
                        BEGIN
                            UPDATE dbo.SidebarMenuCustomLabels
                            SET CustomLabelEn = @En,
                                CustomLabelAr = @Ar,
                                UpdatedAt = GETDATE(),
                                UpdatedBy = @By
                            WHERE NavKey = @NavKey;
                        END
                        ELSE
                        BEGIN
                            INSERT INTO dbo.SidebarMenuCustomLabels (NavKey, CustomLabelEn, CustomLabelAr, UpdatedAt, UpdatedBy)
                            VALUES (@NavKey, @En, @Ar, GETDATE(), @By);
                        END",
                        new { NavKey = k, En = en, Ar = ar, By = updatedBy }, tx);
                }
            }

            tx.Commit();
            InvalidateCache();
        }

        public async Task ResetLabelsAsync(string? key = null)
        {
            using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTableAsync(conn);

            if (string.IsNullOrWhiteSpace(key))
            {
                await conn.ExecuteAsync("DELETE FROM dbo.SidebarMenuCustomLabels");
            }
            else
            {
                await conn.ExecuteAsync("DELETE FROM dbo.SidebarMenuCustomLabels WHERE NavKey = @NavKey", new { NavKey = key.Trim() });
            }

            InvalidateCache();
        }
    }
}
