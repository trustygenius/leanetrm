using System.Text.Json;

namespace OpenEtrm.Api;

/// <summary>Words an account change refused for roles one person should not hold together (D651).</summary>
static class RoleConflicts
{
    /// <summary>The refusal, naming what one person could do from the database's list of the conflicts without a reason.</summary>
    internal static string Refusal(string? hint)
    {
        var duties=hint is null?null:JsonSerializer.Deserialize<string[]>(hint);
        return duties is {Length:>0}
            ?$"With these roles one person could {string.Join("; ",duties)}. Choose other roles, or record why this account needs them."
            :"These roles conflict. Choose other roles, or record why this account needs them.";
    }
    internal const string InvalidReason="Enter the reason as one line of up to 500 characters, with at least one letter or a digit from 0 to 9, and no spaces at either end.";
    internal const string UnusedReason="These roles do not conflict, so there is no reason to record. Clear the reason, or choose the roles it explains.";
}
