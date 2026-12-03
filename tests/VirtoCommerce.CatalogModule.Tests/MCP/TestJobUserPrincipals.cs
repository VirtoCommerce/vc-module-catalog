using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.CatalogModule.MCP.Services;

namespace VirtoCommerce.CatalogModule.Tests.MCP;

// The users of a job, as the platform would sign them in: the test data's job user and requester, or none for any other id.
public class TestJobUserPrincipals(CatalogToolsTestData data) : JobUserPrincipals(null, null)
{
    public override Task<ClaimsPrincipal> CreateAsync(string userId)
    {
        var user = userId switch
        {
            CatalogToolsTestData.JobUserId => data.JobUser,
            CatalogToolsTestData.RequesterId => data.Requester,
            _ => null,
        };

        return Task.FromResult(user);
    }
}
