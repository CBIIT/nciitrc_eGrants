using eGrants.Common;
using eGrants.Services;
using eGrants.Tests.Utilities;

using Microsoft.AspNetCore.Http;

using Xunit;

namespace eGrants.Tests.Unit.Authentication
{
    /// <summary>
    /// Tests for <see cref="CrossIcAccess"/> (EGRANTS-1408): users from other ICs get the same
    /// permissions as NCI users in the same position, so they act under NCI as the authority IC.
    /// </summary>
    public class CrossIcAccessTests
    {
        [Theory]
        [InlineData("NHLBI", true)]
        [InlineData("csr", true)]
        [InlineData("NCI", false)]
        [InlineData("nci", false)]
        [InlineData(" NCI ", false)]
        [InlineData("CA", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsCrossIc_OnlyNonNciIcs(string? ic, bool expected)
        {
            Assert.Equal(expected, CrossIcAccess.IsCrossIc(ic));
        }

        [Theory]
        [InlineData(0, CrossIcAccess.ProgramScope)]     // IC-Coordinator
        [InlineData(1, CrossIcAccess.ProgramScope)]     // Program Staff: read-only, as for NCI
        [InlineData(2, CrossIcAccess.SpecialistScope)]  // Specialist
        [InlineData(7, CrossIcAccess.SpecialistScope)]  // Director: other positions are not blocked
        public void ResolveAccessScope_NonNciUser_UsesSamePositionThresholdAsNci(int positionId, string expected)
        {
            Assert.Equal(expected, CrossIcAccess.ResolveAccessScope("NHLBI", positionId));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void ResolveAccessScope_NciUser_IsNull(int positionId)
        {
            Assert.Null(CrossIcAccess.ResolveAccessScope("NCI", positionId));
        }

        [Fact]
        public void ApplyToSession_NonNciSpecialist_SetsAuthorityIcAndScope()
        {
            var session = new TestSession();

            CrossIcAccess.ApplyToSession(session, "NHLBI", 2);

            Assert.Equal("NCI", session.GetString(CrossIcAccess.AuthorityIcKey));
            Assert.Equal(CrossIcAccess.SpecialistScope, session.GetString(CrossIcAccess.AccessScopeKey));
            // Controllers' EffectiveIc switches to authority_ic when effective_role contains "CrossIc".
            Assert.Contains("CrossIc", session.GetString(CrossIcAccess.EffectiveRoleKey));
        }

        [Fact]
        public void ApplyToSession_NciUser_ClearsStaleKeys()
        {
            // e.g. after deactivating impersonation of a non-NCI user
            var session = new TestSession();
            CrossIcAccess.ApplyToSession(session, "NHLBI", 2);

            CrossIcAccess.ApplyToSession(session, "NCI", 2);

            Assert.Null(session.GetString(CrossIcAccess.AuthorityIcKey));
            Assert.Null(session.GetString(CrossIcAccess.AccessScopeKey));
            Assert.Null(session.GetString(CrossIcAccess.EffectiveRoleKey));
        }

        [Fact]
        public void SessionInfoService_MapsAuthorityIc()
        {
            var session = new TestSession();
            session.SetString("ic", "NHLBI");
            CrossIcAccess.ApplyToSession(session, "NHLBI", 7);

            var info = new SessionInfoService().GetSessionInfo(session);

            Assert.Equal("NHLBI", info.Ic);
            Assert.Equal("NCI", info.AuthorityIc);
        }
    }
}
