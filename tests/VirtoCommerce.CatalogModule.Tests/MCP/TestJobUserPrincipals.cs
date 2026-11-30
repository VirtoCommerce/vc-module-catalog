using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.MCP.Services;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The user a job runs as, as the platform would sign them in: the test data's job user, or none for any other id.
public class TestJobUserPrincipals(CatalogToolsTestData data) : JobUserPrincipals(null, null)
{
    public override Task<ClaimsPrincipal> CreateAsync(string userId)
    {
        return Task.FromResult(data.JobUser != null && userId == CatalogToolsTestData.JobUserId ? data.JobUser : null);
    }
}
