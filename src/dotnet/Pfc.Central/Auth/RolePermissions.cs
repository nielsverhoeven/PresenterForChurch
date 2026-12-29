// SPDX-License-Identifier: GPL-3.0-only
using Pfc.Central.Persistence;
using Pfc.Central.Resources;

namespace Pfc.Central.Auth;

/// <summary>Which role gives which right. The only place where this is written down; the policies are made from it.</summary>
public static class RolePermissions
{
    /// <summary>Every role that exists.</summary>
    public const UserRoles AllRoles = UserRoles.Viewer | UserRoles.LibraryEditor | UserRoles.ServicePlanner | UserRoles.Admin;

    /// <summary>The single roles, in the order pages show them.</summary>
    public static IReadOnlyList<UserRoles> Roles { get; } =
        [UserRoles.Viewer, UserRoles.LibraryEditor, UserRoles.ServicePlanner, UserRoles.Admin];

    /// <summary>Right (policy name) to the roles that have it.</summary>
    public static IReadOnlyDictionary<string, UserRoles> Table { get; } = new Dictionary<string, UserRoles>(StringComparer.Ordinal)
    {
        [Policies.LibraryRead] = AllRoles,
        [Policies.LibraryWrite] = UserRoles.LibraryEditor | UserRoles.Admin,
        [Policies.ServicesWrite] = UserRoles.ServicePlanner | UserRoles.Admin,
        [Policies.ManageDevices] = UserRoles.Admin,
        [Policies.ManageUsers] = UserRoles.Admin,
        [Policies.ViewAudit] = UserRoles.Admin,
        [Policies.ManageSettings] = UserRoles.Admin,
    };

    /// <summary>True when one of <paramref name="roles"/> has the right.</summary>
    public static bool Allows(UserRoles roles, string policy) => Table.TryGetValue(policy, out UserRoles allowed) && (roles & allowed) != 0;

    /// <summary>The names of the roles in the set; each is one role claim.</summary>
    public static string[] Names(UserRoles roles) => [.. Roles.Where(role => roles.HasFlag(role)).Select(role => role.ToString())];

    /// <summary>For people: "Library editor, Service planner", or "No access".</summary>
    public static string Describe(UserRoles roles, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return roles == UserRoles.None ? text["Common.Role.None"] : string.Join(", ", Roles.Where(role => roles.HasFlag(role)).Select(role => Label(role, text)));
    }

    public static string Label(UserRoles role, UiText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["Common.Role." + role];
    }

    /// <summary>A role name (or several, separated by commas) from configuration. False for anything else, numbers included.</summary>
    public static bool TryParse(string? text, out UserRoles roles)
    {
        roles = UserRoles.None;
        foreach (string name in (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            UserRoles found = Roles.FirstOrDefault(role => string.Equals(role.ToString(), name, StringComparison.OrdinalIgnoreCase));
            if (found == UserRoles.None)
            {
                return false;
            }

            roles |= found;
        }

        return roles != UserRoles.None;
    }
}
