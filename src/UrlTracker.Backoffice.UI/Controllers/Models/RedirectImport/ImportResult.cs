using System.Collections.Generic;

namespace UrlTracker.Backoffice.UI.Controllers.Models.RedirectImport;

/// <summary>
/// Contains the result of a CSV import operation
/// </summary>
internal class ImportResult
{
    /// <summary>
    /// Number of successfully imported records
    /// </summary>
    public int SuccessCount { get; }
    
    /// <summary>
    /// Collection of records that failed to import
    /// </summary>
    public IReadOnlyList<FailedImportRecord> FailedRecords { get; }
    
    /// <summary>
    /// A general error message in case the entire import failed
    /// </summary>
    public string? GeneralErrorMessage { get; }
    
    /// <summary>
    /// Creates a new import result
    /// </summary>
    public ImportResult(int successCount, List<FailedImportRecord> failedRecords, string? generalErrorMessage = null)
    {
        SuccessCount = successCount;
        FailedRecords = failedRecords;
        GeneralErrorMessage = generalErrorMessage;
    }
    
    /// <summary>
    /// Returns true if there were any failed records
    /// </summary>
    public bool HasFailures => FailedRecords.Count > 0;
}