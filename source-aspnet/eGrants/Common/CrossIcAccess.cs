using System;

using Microsoft.AspNetCore.Http;

namespace eGrants.Common
{
    /// <summary>
    /// Cross-IC access for users from other ICs (EGRANTS-1408).
    ///
    /// Business rule (BA, EGRANTS-1408): eGrants is now NCI-only. A user from another IC who is
    /// set up in eGrants the same way as an NCI user has the same permissions as an NCI user with
    /// the same position. Positions are not restricted: Program Staff stay read-only and
    /// Specialist and above can write, exactly as for NCI users. Per-document rules are unchanged.
    ///
    /// For such users the session carries <c>authority_ic</c> = NCI, which the document and
    /// institutional-file code uses as the acting IC, and <c>access_scope</c> /
    /// <c>effective_role</c>, which match the cross-IC stored procedure contract
    /// (<c>CrossIcSpecialistBaseline</c> / <c>CrossIcProgramBaseline</c>).
    /// </summary>
    public static class CrossIcAccess
    {
        public const string AuthorityIc = "NCI";
        public const string SpecialistScope = "CrossIcSpecialistBaseline";
        public const string ProgramScope = "CrossIcProgramBaseline";

        public const string AccessScopeKey = "access_scope";
        public const string AuthorityIcKey = "authority_ic";
        public const string EffectiveRoleKey = "effective_role";

        /// <summary>
        /// True when the user's IC is not NCI. "CA" is NCI's IC code and is treated as NCI,
        /// matching the existing check in eGrantsService.
        /// </summary>
        public static bool IsCrossIc(string? ic)
        {
            if (string.IsNullOrWhiteSpace(ic))
                return false;

            var trimmed = ic.Trim();
            return !trimmed.Equals(AuthorityIc, StringComparison.OrdinalIgnoreCase)
                && !trimmed.Equals("CA", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the cross-IC access scope for a non-NCI user, or null for NCI users.
        /// Position above 1 (Specialist and above) can write, the same threshold the stored
        /// procedures and HasDocumentWriteAccess use for NCI users.
        /// </summary>
        public static string? ResolveAccessScope(string? ic, int positionId)
        {
            if (!IsCrossIc(ic))
                return null;

            return positionId > 1 ? SpecialistScope : ProgramScope;
        }

        /// <summary>
        /// Sets the cross-IC session keys for a non-NCI user, or removes them for an NCI user so
        /// stale values do not survive an impersonation switch.
        /// </summary>
        public static void ApplyToSession(ISession session, string? ic, int positionId)
        {
            var scope = ResolveAccessScope(ic, positionId);

            if (scope == null)
            {
                session.Remove(AccessScopeKey);
                session.Remove(AuthorityIcKey);
                session.Remove(EffectiveRoleKey);
                return;
            }

            session.SetString(AccessScopeKey, scope);
            session.SetString(AuthorityIcKey, AuthorityIc);
            session.SetString(EffectiveRoleKey, scope);
        }
    }
}
