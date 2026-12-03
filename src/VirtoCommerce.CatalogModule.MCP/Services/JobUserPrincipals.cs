using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using ModelContextProtocol;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// The principal of the user a job runs as, with the roles and permissions a sign-in gives them, as the MCP module builds
// one for the requester of a change: a job runs outside any request, so it has no signed-in user of its own.
public class JobUserPrincipals(
    Func<UserManager<ApplicationUser>> userManagerFactory,
    IUserClaimsPrincipalFactory<ApplicationUser> claimsPrincipalFactory)
{
    // Null when the user does not exist or is locked out.
    public virtual async Task<ClaimsPrincipal> CreateAsync(string userId)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        using var userManager = userManagerFactory();
        var user = await userManager.FindByIdAsync(userId);
        if (user == null || await userManager.IsLockedOutAsync(user))
        {
            return null;
        }

        return await claimsPrincipalFactory.CreateAsync(user);
    }

    // The requester of an approved change that another user, the approver, approved and runs: the change then does only
    // what both may do. Null without a requester, or when the approver requested the change: the approver's access alone
    // decides.
    public virtual async Task<ClaimsPrincipal> CreateRequesterAsync(string requesterId, string approverId)
    {
        if (string.IsNullOrEmpty(requesterId) || requesterId.EqualsIgnoreCase(approverId))
        {
            return null;
        }

        return await CreateAsync(requesterId)
            ?? throw new McpException("The user who requested the change no longer exists or is locked out.");
    }
}
