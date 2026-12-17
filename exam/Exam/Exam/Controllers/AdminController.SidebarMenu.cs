using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Exam.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Exam.Controllers
{
    public partial class AdminController
    {
        private async Task<bool> CanManageSidebarMenuAsync()
        {
            if (User.IsInRole("Admin")) return true;
            var roles = User.Claims
                .Where(c => c.Type == System.Security.Claims.ClaimTypes.Role || c.Type == "role" || c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role")
                .Select(c => c.Value)
                .ToList();
            return await _examService.HasPermissionAsync(roles, "Admin", "SidebarMenuSettings");
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> SidebarMenuSettings()
        {
            if (!await CanManageSidebarMenuAsync()) return Forbid();
            var svc = HttpContext.RequestServices.GetRequiredService<ISidebarMenuService>();
            var items = await svc.GetAllItemsForAdminAsync();
            return View(items);
        }

        public class SaveSidebarMenuRequest
        {
            public List<SidebarLabelUpdateItem> Items { get; set; } = new();
        }

        [HttpPost]
        [Authorize]
        public async Task<IActionResult> SaveSidebarMenuSettings([FromBody] SaveSidebarMenuRequest request)
        {
            if (!await CanManageSidebarMenuAsync())
                return Json(new { success = false, message = "غير مصرح بتعديل إعدادات القوائم." });
            try
            {
                var svc = HttpContext.RequestServices.GetRequiredService<ISidebarMenuService>();
                string adminName = User.Identity?.Name ?? "Admin";
                await svc.SaveCustomLabelsAsync(request?.Items ?? new List<SidebarLabelUpdateItem>(), adminName);

                var updated = await svc.GetAllItemsForAdminAsync();
                var resolvedMap = updated.ToDictionary(
                    x => x.Key,
                    x => new { en = x.ResolvedLabelEn, ar = x.ResolvedLabelAr, isCustomized = x.IsCustomized });

                return Json(new
                {
                    success = true,
                    message = "تم حفظ أسماء القوائم بنجاح وتطبيقها على جميع المستخدمين في المنصة!",
                    resolvedMap = resolvedMap
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء الحفظ: " + ex.Message });
            }
        }

        public class ResetSidebarMenuRequest
        {
            public string? Key { get; set; }
        }

        [HttpPost]
        [Authorize]
        public async Task<IActionResult> ResetSidebarMenuSettings([FromBody] ResetSidebarMenuRequest? request)
        {
            if (!await CanManageSidebarMenuAsync())
                return Json(new { success = false, message = "غير مصرح باستعادة إعدادات القوائم." });
            try
            {
                var svc = HttpContext.RequestServices.GetRequiredService<ISidebarMenuService>();
                await svc.ResetLabelsAsync(request?.Key);

                var updated = await svc.GetAllItemsForAdminAsync();
                var resolvedMap = updated.ToDictionary(
                    x => x.Key,
                    x => new { en = x.ResolvedLabelEn, ar = x.ResolvedLabelAr, isCustomized = x.IsCustomized });

                return Json(new
                {
                    success = true,
                    message = string.IsNullOrWhiteSpace(request?.Key)
                        ? "تمت استعادة كافة الأسماء الافتراضية للقوائم بنجاح."
                        : "تمت استعادة الاسم الافتراضي بنجاح.",
                    resolvedMap = resolvedMap,
                    items = updated
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "حدث خطأ أثناء الاستعادة: " + ex.Message });
            }
        }
    }
}
