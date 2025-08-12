namespace UrlTracker.Backoffice.UI.Controllers.Models.RedirectImport;

/// <summary>
/// A record that failed to import
/// </summary>
internal class FailedImportRecord
{
    /// <summary>
    /// The raw CSV record that failed
    /// </summary>
    public string RawRecord { get; }
    
    /// <summary>
    /// The error message explaining why the import failed
    /// </summary>
    public string ErrorMessage { get; }
    
    /// <summary>
    /// Creates a new failed import record
    /// </summary>
    public FailedImportRecord(string rawRecord, string errorMessage)
    {
        RawRecord = rawRecord;
        ErrorMessage = errorMessage;
    }
}