namespace eGrants.Models
{
    public class EraGrantFolderQueueItem
    {
        public long QueueId { get; set; }

        public int DocumentId { get; set; }

        public int ApplId { get; set; }

        public int CategoryId { get; set; }

        public string SubCategory { get; set; } = string.Empty;

        public string EraDoctypeCode { get; set; } = string.Empty;

        public string FileName { get; set; } = string.Empty;

        public string UploadedByUserId { get; set; } = string.Empty;

        public string Ic { get; set; } = string.Empty;

        public int RetryCount { get; set; }
    }
}
