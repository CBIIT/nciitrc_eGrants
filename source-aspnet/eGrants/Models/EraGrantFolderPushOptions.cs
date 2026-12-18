using System;

namespace eGrants.Models
{
    public class EraGrantFolderPushOptions
    {
        public bool EnableQueue { get; set; } = true;

        public bool EnableProcessor { get; set; } = false;

        public string EraUrlBase { get; set; } = "https://services.internal.dev.era.nih.gov/";

        public string Endpoint { get; set; } = string.Empty;

        public string EndpointPath { get; set; } = "grantfolder/api/eadditions/upload/{docType}/{applId}/{user}";

        public int PollingIntervalMinutes { get; set; } = 15;

        public int BatchSize { get; set; } = 25;

        public int MaxRetries { get; set; } = 5;

        public int TimeoutSeconds { get; set; } = 60;

        public bool ProcessImmediatelyOnQueue { get; set; } = false;

        public DateTime MinUploadDateUtc { get; set; } = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    }
}
