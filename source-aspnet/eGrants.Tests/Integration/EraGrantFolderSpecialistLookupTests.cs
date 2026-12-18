using System.Threading.Tasks;

using Microsoft.Data.SqlClient;

using Xunit;

namespace eGrants.Tests.Integration
{
    public class EraGrantFolderSpecialistLookupTests
    {
        [DbFact]
        public async Task PeopleLookup_NormalizedNameMatch_ResolvesUserId_ForAnActivePerson()
        {
            await using var conn = new SqlConnection(TestDatabase.ConnectionString);
            await conn.OpenAsync();

            await using var getPersonCmd = new SqlCommand(@"
SELECT TOP 1 person_name
FROM dbo.people
WHERE active = 1
  AND NULLIF(LTRIM(RTRIM(userid)), '') IS NOT NULL
  AND NULLIF(LTRIM(RTRIM(person_name)), '') IS NOT NULL
ORDER BY person_id DESC", conn);

            var personName = (await getPersonCmd.ExecuteScalarAsync())?.ToString();
            Assert.False(string.IsNullOrWhiteSpace(personName),
                "Expected at least one active dbo.people row with a userid and person name.");

            await using var lookupCmd = new SqlCommand(@"
SELECT TOP 1 userid
FROM dbo.people
WHERE active = 1
  AND (
       UPPER(LTRIM(RTRIM(REPLACE(REPLACE(person_name, CHAR(9), ''), CHAR(160), ''))))
           = UPPER(LTRIM(RTRIM(REPLACE(REPLACE(@person_name, CHAR(9), ''), CHAR(160), ''))))
    OR UPPER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(person_name)), CHAR(9), ''), CHAR(160), ''), ',', ''), ' ', ''), '.', ''))
           = UPPER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(@person_name)), CHAR(9), ''), CHAR(160), ''), ',', ''), ' ', ''), '.', ''))
  )
ORDER BY person_id DESC", conn);

            lookupCmd.Parameters.AddWithValue("@person_name", personName);

            var userId = (await lookupCmd.ExecuteScalarAsync())?.ToString();

            Assert.False(string.IsNullOrWhiteSpace(userId),
                "Expected normalized specialist userid lookup to resolve for an active person.");
        }

        [DbFact]
        public async Task PeopleLookup_NormalizedNameMatch_IsCaseAndWhitespaceInsensitive_ForAnActivePerson()
        {
            await using var conn = new SqlConnection(TestDatabase.ConnectionString);
            await conn.OpenAsync();

            await using var getPersonCmd = new SqlCommand(@"
SELECT TOP 1 person_name
FROM dbo.people
WHERE active = 1
  AND NULLIF(LTRIM(RTRIM(userid)), '') IS NOT NULL
  AND NULLIF(LTRIM(RTRIM(person_name)), '') IS NOT NULL
ORDER BY person_id DESC", conn);

            var personName = (await getPersonCmd.ExecuteScalarAsync())?.ToString();
            Assert.False(string.IsNullOrWhiteSpace(personName),
                "Expected at least one active dbo.people row with a userid and person name.");

            var normalizedVariant = "  " + personName!
                .Replace(",", string.Empty)
                .Replace(".", string.Empty)
                .Replace("\t", string.Empty)
                .Replace("\u00A0", string.Empty)
                .Trim()
                .ToLowerInvariant()
                .Replace(" ", "   ") + "  ";

            await using var lookupCmd = new SqlCommand(@"
SELECT TOP 1 userid
FROM dbo.people
WHERE active = 1
  AND (
       UPPER(LTRIM(RTRIM(REPLACE(REPLACE(person_name, CHAR(9), ''), CHAR(160), ''))))
           = UPPER(LTRIM(RTRIM(REPLACE(REPLACE(@person_name, CHAR(9), ''), CHAR(160), ''))))
    OR UPPER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(person_name)), CHAR(9), ''), CHAR(160), ''), ',', ''), ' ', ''), '.', ''))
           = UPPER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(@person_name)), CHAR(9), ''), CHAR(160), ''), ',', ''), ' ', ''), '.', ''))
  )
ORDER BY person_id DESC", conn);

            lookupCmd.Parameters.AddWithValue("@person_name", normalizedVariant);

            var userId = (await lookupCmd.ExecuteScalarAsync())?.ToString();

            Assert.False(string.IsNullOrWhiteSpace(userId),
                "Expected normalized specialist userid lookup to resolve with case and whitespace differences.");
        }
    }
}
