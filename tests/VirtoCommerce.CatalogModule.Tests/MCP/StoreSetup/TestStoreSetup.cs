using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.MCP.Core;
using VirtoCommerce.MCP.Core.Extensions;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.MCP.StoreSetup;
using VirtoCommerce.StoreModule.Core.Model;

namespace VirtoCommerce.CatalogModule.Tests.MCP.StoreSetup;

// A store's setup over Catalog's parts as the Store module runs it, whose tools are no package: the parts by name, as the
// other modules' parts follow Store's own (StoreSetupService.GetParts); a call's sections planned in that order on one
// context, so each part sees the store as the parts before it leave it (StoreSetupService.PlanRequestAsync); every plan's
// permissions checked with its part's scope type before anything is shown or applied, so a section the user may not
// change is refused (StoreSetupTools.EnsurePartPermissions); the parts that change applied in the same order
// (StoreSetupService.ApplyAsync); and a part's state shown only with its read permission (get_store,
// StoreOverviewTools.GetPartStateAsync).
public class TestStoreSetup(params IStoreSetupPart[] parts)
{
    public IList<IStoreSetupPart> Parts { get; } = parts.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();

    // get_store's parts: each part's state, or what reading it needs.
    public async Task<IDictionary<string, object>> GetStatesAsync(ClaimsPrincipal user, Store store)
    {
        var states = new Dictionary<string, object>();

        foreach (var part in Parts.OfType<IStoreSetupState>())
        {
            states[part.Name] = IsAllowed(user, part.Permissions?.Read, part.Permissions?.ScopeType, store.Id)
                ? await part.GetStateAsync(store.CloneTyped())
                : $"Not shown: needs {part.Permissions?.Read}.";
        }

        return states;
    }

    // apply_store_setup, or create_configured_store for a new store: the context with the plans of the sections, refused
    // with McpForbiddenException when the user lacks a permission a plan needs; applied unless dryRun or a plan's errors.
    public async Task<StoreSetupContext> RunAsync(ClaimsPrincipal user, Store store, IDictionary<string, object> sections, bool isNewStore = false,
        bool dryRun = true)
    {
        var context = new StoreSetupContext { Store = store, IsNewStore = isNewStore };
        var planned = Parts.OfType<IStoreSetupSection>().Where(x => sections.ContainsKey(x.Name)).ToList();

        foreach (var part in planned)
        {
            context.Plans[part.Name] = await part.PlanAsync(context, sections[part.Name]);
        }

        foreach (var part in planned)
        {
            foreach (var permission in context.Plans[part.Name].RequiredPermissions ?? [isNewStore ? part.Permissions?.Create : part.Permissions?.Update])
            {
                if (!IsAllowed(user, permission, part.Permissions?.ScopeType, store.Id))
                {
                    throw new McpForbiddenException($"Your {permission} permission does not cover store '{store.Id}'.");
                }
            }
        }

        if (!dryRun && context.Plans.Values.All(x => x.Errors.Count == 0))
        {
            foreach (var part in planned.Where(x => context.Plans[x.Name].Changes.Count > 0))
            {
                await part.ApplyAsync(context, context.Plans[part.Name]);
            }
        }

        return context;
    }

    // StoreAccess.IsAllowed: a permission whose module cannot limit it to stores counts only when it is granted globally.
    private static bool IsAllowed(ClaimsPrincipal user, string permission, string scopeType, string storeId)
    {
        var grant = user.GetMcpPermissionGrant(permission);

        return grant != null && (string.IsNullOrEmpty(scopeType) ? grant.IsGlobal : grant.Allows(scopeType, storeId));
    }
}
