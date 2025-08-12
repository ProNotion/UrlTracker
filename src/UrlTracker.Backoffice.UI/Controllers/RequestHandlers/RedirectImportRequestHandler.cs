using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Infrastructure.Scoping;
using UrlTracker.Backoffice.UI.Controllers.Models.RedirectImport;
using UrlTracker.Core;
using UrlTracker.Core.Abstractions;
using UrlTracker.Core.Models;

namespace UrlTracker.Backoffice.UI.Controllers.RequestHandlers
{
    internal interface IRedirectImportRequestHandler
    {
        Task<Stream> ExportAsLegacyCSVAsync();
        Task<Stream> ExportExampleLegacyCSVAsync();
        Task<ImportResult> ImportCSVAsync(ImportRedirectRequest request);
    }

    internal class RedirectImportRequestHandler : IRedirectImportRequestHandler
    {
        private readonly IScopeProvider _scopeProvider;
        private readonly IRedirectService _redirectService;
        private readonly IUmbracoContextFactoryAbstraction _umbracoContextFactoryAbstraction;
        private readonly ILogger<RedirectImportRequestHandler> _logger;
        private const string _defaultDelimiter = ",";

        public RedirectImportRequestHandler(
            IScopeProvider scopeProvider,
            IRedirectService redirectService,
            IUmbracoContextFactoryAbstraction umbracoContextFactoryAbstraction,
            ILogger<RedirectImportRequestHandler> logger)
        {
            _scopeProvider = scopeProvider;
            _redirectService = redirectService;
            _umbracoContextFactoryAbstraction = umbracoContextFactoryAbstraction;
            _logger = logger;
        }

        public async Task<ImportResult> ImportCSVAsync(ImportRedirectRequest request)
        {
            var failedImports = new List<FailedImportRecord>();
            var stream = request.Redirects.OpenReadStream();
            string delimiter;
            
            // Peek at the first line to determine delimiter
            using (var reader = new StreamReader(stream, leaveOpen: true))
            {
                var firstLine = await reader.ReadLineAsync();
                delimiter = GetPreferredDelimiter(firstLine);
            }
            
            // Reset the stream position to be able to read it again
            stream.Seek(0, SeekOrigin.Begin);
            using var sr = new StreamReader(stream);

            using CsvReader cr = new(sr,
                new CsvConfiguration(CultureInfo.InvariantCulture)
                {
                    Delimiter = delimiter,
                    HasHeaderRecord = true,
                    MissingFieldFound = args =>
                    {
                        var headers = args.HeaderNames != null ? string.Join(", ", args.HeaderNames) : "unknown";
                        var message =
                            $"Missing field '{headers}' at index {args.Index} on row {args.Context.Parser.RawRow}";
                        _logger.LogWarning("[MissingFieldFound] Index {Index}: {HeaderNames}", args.Index,
                            string.Join(", ", args.HeaderNames ?? []));
                        // Don't throw, just log and continue
                        failedImports.Add(new FailedImportRecord(args.Context.Parser.RawRecord, message));
                    },
                    BadDataFound = args =>
                    {
                        var message = $"Bad data found: '{args.Field}' in record: '{args.RawRecord}'";
                        _logger.LogWarning($"[BadDataFound] RawRecord: {args.RawRecord}");
                        // Don't throw, just log and continue
                        failedImports.Add(new FailedImportRecord(args.Context.Parser.RawRecord, message));
                    },
                    ReadingExceptionOccurred = args =>
                    {
                        _logger.LogWarning(args.Exception, "[ReadingException] Problem reading import file.");
                        failedImports.Add(new FailedImportRecord(
                            "[File reading error]", 
                            $"Reading exception: {args.Exception.Message}"));
                        return true; // Return true to suppress the exception
                    },
                    HeaderValidated = null,
                    IgnoreBlankLines = true,
                    TrimOptions = TrimOptions.Trim
                });
            
            // Ensure all empty strings are treated as null values
            cr.Context.TypeConverterOptionsCache.GetOptions<string>().NullValues.Add("");

            // As preparation for later:
            //    Using the headers, we can determine which import strategy to use to import all records appropriately
            await cr.ReadAsync();
            cr.ReadHeader();
            var headerRecord = cr.HeaderRecord;

            if (headerRecord == null || headerRecord.Length == 0)
            {
                return new ImportResult(0, failedImports, "No headers found in the CSV.");
            }
            
            int numberOfRedirects = 0;
            int successfulImports = 0;
            
            while (await cr.ReadAsync())
            {
                try
                {
                    // Increment this early or we won't be reporting the correct row
                    numberOfRedirects++;
                    
                    var record = cr.GetRecord<CsvRedirect>();

                    // Skip the record as we were unable to read it
                    if (record == null)
                    {
                        var errorMessage = $"Problem reading row {cr.Context.Parser.Row}: {cr.Context.Parser.RawRecord}";
                        _logger.LogWarning(errorMessage);
                        failedImports.Add(new FailedImportRecord(cr.Context.Parser.RawRecord, errorMessage));
                        continue; // Skip to the next record
                    }

                    var redirect = CreateRedirectFromCsv(record);
                    await _redirectService.AddAsync(redirect);

                    successfulImports++;
                }
                catch (Exception ex)
                {
                    // Get the actual row number from the CSV reader context
                    var rowNumber = cr.Context.Parser.Row;
            
                    // Log the error and continue
                    var errorMessage = $"An error occurred while importing redirect on line {rowNumber}: {ex.Message}";
                    _logger.LogError(ex, errorMessage);
                    failedImports.Add(new FailedImportRecord(cr.Context.Parser.RawRecord, errorMessage));
                }
            }

            return new ImportResult(successfulImports, failedImports);
        }

        public async Task<Stream> ExportAsLegacyCSVAsync()
        {
            var redirects = await _redirectService.GetAsync();
            return await ExportRedirectsAsLegacyCSVAsync(redirects);
        }

        public Task<Stream> ExportExampleLegacyCSVAsync()
        {
            using var cref = _umbracoContextFactoryAbstraction.EnsureUmbracoContext();

            var exampleContent = cref.GetContentAtRoot().FirstOrDefault();
            var cultureKvp = exampleContent?.Cultures.FirstOrDefault();
            var culture = cultureKvp.HasValue ? cultureKvp.Value.Key : null;

            // We are hardcoding redirects here, because they serve as examples.
            //    They show how a correctly formatted redirect might look.
            return ExportRedirectsAsLegacyCSVAsync(new[]
            {
                new Redirect
                {
                    Force = true,
                    Id = 1,
                    Inserted = DateTime.UtcNow.Date,
                    Key = Guid.NewGuid(),
                    Permanent = true,
                    RetainQuery = true,
                    Source = new UrlSourceStrategy("https://example.com/lorem/ipsum"),
                    Target = new ContentPageTargetStrategy(exampleContent, culture),
                },
                new Redirect
                {
                    Force = false,
                    Id = 2,
                    Inserted = DateTime.UtcNow.Date,
                    Key = Guid.NewGuid(),
                    Permanent = false,
                    RetainQuery = false,
                    Source = new RegexSourceStrategy("^[0-9]+$"),
                    Target = new UrlTargetStrategy("https://example.com/lorem/ipsum")
                }
            });
        }

        private async Task<Stream> ExportRedirectsAsLegacyCSVAsync(IEnumerable<Redirect> redirects)
        {
            var csvRedirects = redirects.Select(CreateCsvRow);

            MemoryStream result = new();
            using StreamWriter sw = new(result, leaveOpen: true);
            using CsvWriter cw = new(sw,
                new CsvConfiguration(CultureInfo.InvariantCulture) { Delimiter = ",", NewLine = Environment.NewLine });

            cw.WriteHeader<CsvRedirect>();
            await cw.NextRecordAsync().ConfigureAwait(false);
            await cw.WriteRecordsAsync<CsvRedirect>(csvRedirects).ConfigureAwait(false);

            await cw.FlushAsync().ConfigureAwait(false);

            result.Position = 0;

            return result;
        }

        private CsvRedirect CreateCsvRow(Redirect redirect)
        {
            /* NOTE: export does not support redirects by extensions
             *
             * This mapping device only supports exports using core source and target types.
             * That's because the import and export functions are not to be changed in the initial update.
             * This mapping logic needs to be re-evaluated once the new export feature is built.
             */
            var result = new CsvRedirect
            {
                Force = redirect.Force,
                PassThroughQueryString = redirect.RetainQuery,
                TargetStatusCode = redirect.Permanent ? StatusCodes.Status301MovedPermanently : StatusCodes.Status302Found
            };

            switch (redirect.Source)
            {
                case UrlSourceStrategy strategy: result.SourceUrl = strategy.Value; break;
                case RegexSourceStrategy strategy: result.SourceRegex = strategy.Value; break;
            }

            /* NOTE: sqewed translations
             * Content redirects no longer rely on a root node. The root node will therefore never be populated.
             * This is only for backwards compatibility with the old import/export model
             *
             * ALSO NOTE: it is possible that the content no longer exists.
             * rows that are generated by such redirects will cause errors during import.
             * The mapper is not responsible for what makes it into the file
             */
            switch (redirect.Target)
            {
                case UrlTargetStrategy strategy: result.TargetUrl = strategy.Url; break;
                case ContentPageTargetStrategy strategy: result.TargetNodeId = strategy.Content?.Id; result.Culture = strategy.Culture; break;
                case MediaTargetStrategy strategy: result.TargetNodeId = strategy.Content?.Id; break;
            }

            return result;
        }

        private Redirect CreateRedirectFromCsv(CsvRedirect csvRedirect)
        {
            var result = new Redirect
            {
                Force = csvRedirect.Force,
                RetainQuery = csvRedirect.PassThroughQueryString,
                Permanent = csvRedirect.TargetStatusCode == StatusCodes.Status301MovedPermanently
            };

            if (!string.IsNullOrWhiteSpace(csvRedirect.SourceUrl))
            {
                result.Source = new UrlSourceStrategy(csvRedirect.SourceUrl);
            }

            if (!string.IsNullOrWhiteSpace(csvRedirect.SourceRegex))
            {
                result.Source = new RegexSourceStrategy(csvRedirect.SourceRegex);
            }

            if (csvRedirect.TargetNodeId.HasValue)
            {
                using var cref = _umbracoContextFactoryAbstraction.EnsureUmbracoContext();
                var targetcontent = cref.GetContentById(csvRedirect.TargetNodeId.Value);
                var targetmedia = cref.GetMediaById(csvRedirect.TargetNodeId.Value);

                if (targetcontent is not null)
                {
                    result.Target = new ContentPageTargetStrategy(targetcontent, csvRedirect.Culture);
                }
                else if (targetmedia is not null)
                {
                    result.Target = new MediaTargetStrategy(targetmedia);
                }

                if (result.Target == null)
                {
                    if (csvRedirect.TargetNodeId.HasValue)
                    {
                        _logger.LogWarning(
                            "Target is null because targetcontent could not be found for {TargetNodeId}.",
                            csvRedirect.TargetNodeId);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(csvRedirect.TargetUrl))
            {
                result.Target = new UrlTargetStrategy(csvRedirect.TargetUrl);
            }

            var advanced
                = result.Source is RegexSourceStrategy
                  || result.Force is true
                  || result.RetainQuery is false;

            result.Advanced = advanced;

            return result;
        }

        /// <summary>
        /// Determines the delimiter used in the given line of text.
        /// The method identifies whether the delimiter is a comma or a semicolon based on their occurrence in the line.
        /// Returns comma by default if both delimiters have the same count or if the input line is empty.
        /// </summary>
        /// <param name="line">The input line of text to analyze for delimiter detection.</param>
        /// <returns>A string representing the detected delimiter e.g. either "," or ";".</returns>
        private string GetPreferredDelimiter(string? line)
        {
            if (string.IsNullOrEmpty(line)) return _defaultDelimiter;

            int countCommas(string? str) => str.Count(c => c == ',');
            int countSemicolons(string? str) => str.Count(c => c == ';');

            return countSemicolons(line) > countCommas(line) ? ";" : _defaultDelimiter;
        }
    }
}