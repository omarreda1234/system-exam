using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace Exam.Controllers
{
    public partial class AdminController
    {
        [HttpGet("Admin/GetWaveAssignmentTopicOptions")]
        [Authorize]
        public async Task<IActionResult> GetWaveAssignmentTopicOptions(int waveId = 0)
        {
            try
            {
                using var conn = new SqlConnection(_connectionString);
                await conn.OpenAsync();

                var categoriesRaw = (await conn.QueryAsync<dynamic>(@"
                    SELECT C.Id, C.CategoryName
                    FROM dbo.Categories C WITH (NOLOCK)
                    LEFT JOIN dbo.ExamTypes ET WITH (NOLOCK) ON C.ExamTypeId = ET.Id
                    WHERE C.ExamTypeId = 2
                       OR LOWER(ISNULL(ET.TypeName, '')) LIKE '%wave%'
                       OR (@WaveId > 0 AND C.Id IN (
                           SELECT DISTINCT E.CategoryId
                           FROM dbo.Exams E WITH (NOLOCK)
                           WHERE E.WaveId = @WaveId AND E.CategoryId IS NOT NULL
                       ))
                    ORDER BY C.CategoryName ASC",
                    new { WaveId = waveId })).ToList();

                var categoryIds = categoriesRaw.Select(c => (int)c.Id).Distinct().ToList();
                var topicsRaw = categoryIds.Any()
                    ? (await conn.QueryAsync<dynamic>(@"
                        SELECT T.Id, T.TopicName, T.CategoryId
                        FROM dbo.Topics T WITH (NOLOCK)
                        WHERE T.CategoryId IN @CatIds
                        ORDER BY T.Id ASC",
                        new { CatIds = categoryIds })).ToList()
                    : new List<dynamic>();

                var categories = categoriesRaw.Select(cat =>
                {
                    int catId = (int)cat.Id;
                    string catName = (string)(cat.CategoryName ?? "");
                    var topics = topicsRaw
                        .Where(t => (int)t.CategoryId == catId)
                        .Select(t => new
                        {
                            topicId = (int)t.Id,
                            topicName = (string)(t.TopicName ?? "")
                        })
                        .Where(t => !string.IsNullOrWhiteSpace(t.topicName))
                        .ToList();

                    return new
                    {
                        categoryId = catId,
                        categoryName = catName,
                        topics = topics
                    };
                }).ToList();

                return Json(new { success = true, categories = categories });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message, categories = Array.Empty<object>() });
            }
        }
    }
}
