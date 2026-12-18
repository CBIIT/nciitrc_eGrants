namespace eGrants.Models
{
    public class EraGrantFolderQueueRequest
    {
        public int DocumentId { get; set; }

        public int ApplId { get; set; }

        public int CategoryId { get; set; }

        public string SubCategory { get; set; } = string.Empty;

        public string FileName { get; set; } = string.Empty;

        public string FilePath { get; set; } = string.Empty;

        public string UploadedByUserId { get; set; } = string.Empty;

        public string Ic { get; set; } = string.Empty;

        public string SourceAction { get; set; } = string.Empty;

        public DateTime UploadedOnUtc { get; set; } = DateTime.UtcNow;
    }
}
