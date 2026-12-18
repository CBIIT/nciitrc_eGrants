using System;
using System.IO;

using Xunit;

namespace eGrants.Tests.Integration
{
    public class EraGrantFolderPushArtifactsTests
    {
        [Fact]
        public void Required_Backend_Scripts_Exist()
        {
            var projectDir = FindWebProjectDirectory();

            Assert.True(File.Exists(Path.Combine(projectDir, "Database", "Scripts", "eGrants-1401_create_era_grant_folder_push_backend.sql")));
            Assert.True(File.Exists(Path.Combine(projectDir, "Database", "Scripts", "eGrants-1401_add_queued_upload_snapshot.sql")));
            Assert.True(File.Exists(Path.Combine(projectDir, "Database", "Scripts", "eGrants-1401_create_era_grant_folder_push_backend_BACKOUT.sql")));
            Assert.True(File.Exists(Path.Combine(projectDir, "Database", "Scripts", "eGrants-1401_era_push_queue_operational_queries.sql")));
        }

        [Fact]
        public void Readme_Documents_Scheduled_Push()
        {
            var projectDir = FindWebProjectDirectory();
            var readmePath = Path.Combine(projectDir, "README.md");

            Assert.True(File.Exists(readmePath));

            var readme = File.ReadAllText(readmePath);

            Assert.Contains("Scheduled eRA Grant Folder Push", readme);
            Assert.Contains("How it operates", readme);
            Assert.Contains("eGrants-1401_create_era_grant_folder_push_backend.sql", readme);
        }

        private static string FindWebProjectDirectory()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);

            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "eGrants");
                if (File.Exists(Path.Combine(candidate, "eGrants.csproj")))
                {
                    return candidate;
                }

                if (File.Exists(Path.Combine(dir.FullName, "eGrants.csproj")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new InvalidOperationException("Could not locate eGrants project directory.");
        }
    }
}
