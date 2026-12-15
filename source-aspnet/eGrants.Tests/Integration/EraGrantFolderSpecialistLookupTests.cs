using System;
using System.Threading.Tasks;

using Microsoft.Data.SqlClient;

using Xunit;

namespace eGrants.Tests.Integration
{
    public class EraGrantFolderSpecialistLookupTests
    {
        [DbFact]
        public async Task PeopleLookup_NormalizedNameMatch_ResolvesUserId_ForBustillosJohn()
        {
            const string specialistName = "BUSTILLOS, JOHN";

            await using var conn = new SqlConnection(TestDatabase.ConnectionString);
            await conn.OpenAsync();

            await using var cmd = new SqlCommand(@"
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

            cmd.Parameters.AddWithValue("@person_name", specialistName);

            var userIdObj = await cmd.ExecuteScalarAsync();
            var userId = userIdObj?.ToString();

            Assert.False(string.IsNullOrWhiteSpace(userId),
                "Expected specialist userid lookup for 'BUSTILLOS, JOHN' to resolve from dbo.people.");
        }

        [DbFact]
        public async Task PeopleLookup_NormalizedNameMatch_IsCaseAndWhitespaceInsensitive_ForBustillosJohn()
        {
            const string specialistNameVariant = "  bustillos john  ";

            await using var conn = new SqlConnection(TestDatabase.ConnectionString);
            await conn.OpenAsync();

            await using var cmd = new SqlCommand(@"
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

            cmd.Parameters.AddWithValue("@person_name", specialistNameVariant);

            var userIdObj = await cmd.ExecuteScalarAsync();
            var userId = userIdObj?.ToString();

            Assert.False(string.IsNullOrWhiteSpace(userId),
                "Expected normalized specialist userid lookup to resolve for variant 'bustillos john'.");
        }
    }
}
