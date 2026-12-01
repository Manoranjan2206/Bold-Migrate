using Microsoft.AspNetCore.Mvc;
using System.IO.Compression;

namespace WordToRDL.Controllers
{
    [ApiController]
    [Route("api")]
    public class ConversionController : ControllerBase
    {
        #region Constants

        private const long _maxFileSize = 20 * 1024 * 1024;

        #endregion

        #region Fields

        /// <summary>
        /// Gets or sets the path of the JSON file that stores the conversion status.
        /// </summary>
        private string? _jsonFilePath;

        /// <summary>
        /// Gets or sets the path of the CSV file.
        /// </summary>
        private string? _csvFilePath;

        /// <summary>
        /// Gets or sets the path of the Word file.
        /// </summary>
        private string? _wordFilePath;

        /// <summary>
        /// Gets or sets a value indicating whether the data source is enabled.
        /// </summary>
        private bool _enableDataSource;

        /// <summary>
        /// Gets or sets the path for logging errors during conversion.
        /// </summary>
        private string? _errorLogPath;

        /// <summary>
        /// Gets or sets the path of the RDL file.
        /// </summary>
        private string? _rdlFilePath;

        /// <summary>
        /// Gets or sets the error message generated during conversion.
        /// </summary>
        private string? _errorContent;

        /// <summary>
        /// Gets or sets the word to rdl completion time.
        /// </summary>
        private string? _endTime;

        #endregion

        #region Methods

        [HttpPost("word-to-rdl")]
        public async Task<IActionResult> WordToRDL()
        {
            string uploadsPath = string.Empty;
            string startTime = string.Empty;
            string guid = string.Empty;

            try
            {
                // Create the temporary location to save the file.
                guid = Guid.NewGuid().ToString();
                var dateTime = DateTime.Now.ToString("ddMMyyyy_HHmm");
                uploadsPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", $"{guid}_{dateTime}");

                if (!Directory.Exists(uploadsPath))
                {
                    Directory.CreateDirectory(uploadsPath);
                }

                LoggerManager.ConfigureLog4Net(Path.Combine(uploadsPath, "errorlog.log"));
                _errorLogPath = Path.Combine(uploadsPath, "errorlog.log");

                // Create the json file to store the status of word to rdl conversion.
                var destinationFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "appdata");

                if (!Directory.Exists(destinationFolder))
                {
                    Directory.CreateDirectory(destinationFolder);
                }
                _jsonFilePath = Path.Combine(destinationFolder, "infolog.json");

                var formCollection = await Request.ReadFormAsync();
                startTime = DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss");

                // Extract files
                var docFile = formCollection?.Files?.FirstOrDefault(file => file.Name == "docFile");
                var csvFile = formCollection?.Files?.FirstOrDefault(file => file.Name == "csvFile");
                _enableDataSource = formCollection != null && formCollection.ContainsKey("enableDataSource") &&
                    bool.Parse(formCollection["enableDataSource"]);

                // Validate input parameters
                var validationResult = ValidateInput(docFile, csvFile);
                if (validationResult != null)
                    return validationResult;

                // Save uploaded files
                await SaveUploadedFilesAsync(docFile!, csvFile, uploadsPath);

                // Process RDL conversion
                var conversionResult = await ProcessRDLConversionAsync(
                    docFile!.FileName!,
                    uploadsPath);

                if (conversionResult == null)
                {
                    throw new Exception(this._errorContent);
                }

                return conversionResult;
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(this._errorContent))
                {
                    LoggerManager.LogError($"Exception: {ex.Message}.\nStackTrace: {ex.StackTrace}.");
                }

                var errorMessage = $"An unexpected error occurred during file conversion: {ex.Message}. Please try again...";
                return StatusCode(StatusCodes.Status500InternalServerError, errorMessage);
            }
            finally
            {
                if (!String.IsNullOrEmpty(_jsonFilePath))
                {
                    // Update the word to rdl conversion status in json file
                    LoggerManager.LogDetails(guid, _jsonFilePath, startTime, !string.IsNullOrEmpty(this._endTime) ? this._endTime : DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss"), !string.IsNullOrEmpty(this._endTime) ? "Success" : "Failed");
                }
                LoggerManager.ShutdownLog4Net();

                if (System.IO.File.Exists(_errorLogPath) && !string.IsNullOrEmpty(_jsonFilePath))
                {
                    LoggerManager.LogErrorJSON(guid, System.IO.File.ReadAllText(_errorLogPath), _jsonFilePath);
                }
                this.Dispose();

                // Delete the folder
                if (!string.IsNullOrEmpty(uploadsPath))
                {
                    DeleteFiles(uploadsPath);
                }
            }
        }

        private IActionResult? ValidateInput(IFormFile? docFile, IFormFile? csvFile)
        {
            if (docFile == null)
            {
                var errorMessage = "Word document file is required. Please upload a valid Word document.";
                LoggerManager.LogError(errorMessage);
                return BadRequest(errorMessage);
            }

            if (docFile.Length == 0)
            {
                const string errorMessage = "Word document file is empty. Please upload a file with content.";
                LoggerManager.LogError(errorMessage);
                return BadRequest(errorMessage);
            }

            if (docFile.Length > _maxFileSize)
            {
                var errorMessage = $"File size ({docFile.Length / (1024.0 * 1024.0):F2} MB) exceeds the maximum allowed size of {_maxFileSize / (1024 * 1024)} MB.";
                LoggerManager.LogError(errorMessage);
                return BadRequest(errorMessage);
            }

            if (_enableDataSource)
            {
                if (csvFile == null)
                {
                    const string errorMessage = "CSV file is required when data source is enabled. Please upload a valid CSV file.";
                    LoggerManager.LogError(errorMessage);
                    return BadRequest(errorMessage);
                }

                if (csvFile.Length == 0)
                {
                    const string errorMessage = "CSV file is empty. Please upload a file with content.";
                    LoggerManager.LogError(errorMessage);
                    return BadRequest(errorMessage);
                }
            }

            return null;
        }

        private async Task SaveUploadedFilesAsync(
            IFormFile docFile, IFormFile? csvFile, string uploadsPath)
        {
            try
            {
                // Save Word document
                _wordFilePath = Path.Combine(uploadsPath, docFile.FileName!);

                using (var docStream = new FileStream(_wordFilePath, FileMode.Create, FileAccess.Write))
                {
                    await docFile.CopyToAsync(docStream);
                }

                // Save CSV file if data source is enabled
                if (_enableDataSource && csvFile != null && csvFile.Length > 0)
                {
                    _csvFilePath = Path.Combine(uploadsPath, csvFile.FileName!);

                    using (var csvStream = new FileStream(_csvFilePath, FileMode.Create, FileAccess.Write))
                    {
                        await csvFile.CopyToAsync(csvStream);
                    }
                }
            }
            catch (Exception ex)
            {
                var errorMessage = $"Failed to save uploaded file(s): {ex.Message}";
                LoggerManager.LogError($"Exception: {errorMessage}.\nStackTrace: {ex.StackTrace}.");
                throw new Exception(errorMessage);
            }
        }

        private async Task<IActionResult?> ProcessRDLConversionAsync(
            string originalFileName, string uploadsPath)
        {
            try
            {
                // Convert Word to RDL
                var rdlHelper = new RDLHelper();
                using var reportDefStream = rdlHelper.ConvertToRDL(_wordFilePath!, string.Empty, string.Empty, _csvFilePath!, _enableDataSource);
                // Save the RDL stream to a file
                var rdlFileName = Path.ChangeExtension(originalFileName, ".rdl");
                _rdlFilePath = Path.Combine(uploadsPath, rdlFileName);

                using (var rdlFileStream = new FileStream(_rdlFilePath, FileMode.Create, FileAccess.Write))
                {
                    await reportDefStream.CopyToAsync(rdlFileStream);
                }

                // Word to RDL conversion completion time.
                this._endTime = DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss");

                return await CreateResponseAsync(uploadsPath, rdlFileName, originalFileName);
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(_errorContent))
                {
                    this._errorContent = "Word to RDL conversion failed: " + ex.Message;
                    LoggerManager.LogError($"Exception: {this._errorContent}.\nStackTrace: {ex.StackTrace}.");
                }

                return null;
            }
        }

        private async Task<IActionResult?> CreateResponseAsync(string uploadsPath, string rdlFileName, string originalFileName)
        {
            var errorLogInfo = new FileInfo(_errorLogPath!);
            var rdlFileInfo = new FileInfo(_rdlFilePath!);
            string errorLogContent = string.Empty;

            if (errorLogInfo.Exists)
            {
                using var stream = new FileStream(_errorLogPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                errorLogContent = await reader.ReadToEndAsync();
            }

            try
            {
                if (errorLogInfo.Length > 0 && rdlFileInfo.Length > 0)
                {
                    // Both RDL and error log exist, create zip
                    return await CreateZipResponseAsync(uploadsPath, rdlFileName, originalFileName, errorLogContent);
                }
                else if (rdlFileInfo.Length > 0)
                {
                    // Only RDL file exists
                    var rdlBytes = await System.IO.File.ReadAllBytesAsync(_rdlFilePath!);

                    return Ok(new ResponseModel
                    {
                        FileBytes = rdlBytes,
                        ContentType = "application/rdl"
                    });
                }
                else if (errorLogInfo.Length > 0)
                {
                    // Only error log exists
                    var errorLogBytes = await System.IO.File.ReadAllBytesAsync(_errorLogPath!);

                    return Ok(new ResponseModel
                    {
                        FileBytes = errorLogBytes,
                        ErrorMessage = errorLogContent,
                        ContentType = "application/log"
                    });
                }
                else
                {
                    throw new Exception("No output data.");
                }
            }
            catch (Exception ex)
            {
                this._errorContent = $"Failed to create response: {ex.Message}";
                LoggerManager.LogError($"Exception: {this._errorContent}.\nStackTrace: {ex.StackTrace}.");
                return null;
            }
        }

        private async Task<IActionResult> CreateZipResponseAsync(string uploadsPath, string rdlFileName,
            string originalFileName, string errorLogContent)
        {
            var zipFileName = Path.ChangeExtension(originalFileName, ".zip");
            var zipFilePath = Path.Combine(uploadsPath, zipFileName);

            using (var zipStream = new FileStream(zipFilePath, FileMode.Create))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
            {
                // Add RDL file to zip
                var rdlEntry = archive.CreateEntry(rdlFileName);
                using (var entryStream = rdlEntry.Open())
                {
                    using var rdlStream = new FileStream(_rdlFilePath!, FileMode.Open, FileAccess.Read);
                    await rdlStream.CopyToAsync(entryStream);
                }

                // Add error log to zip if it has content
                var logFileInfo = new FileInfo(_errorLogPath!);
                if (logFileInfo.Length > 0)
                {
                    var logEntry = archive.CreateEntry("errorlog.log");
                    using var logEntryStream = logEntry.Open();
                    {
                        using var logStream = new FileStream(_errorLogPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        await logStream.CopyToAsync(logEntryStream);
                    }
                }
            }

            var zipBytes = await System.IO.File.ReadAllBytesAsync(zipFilePath);

            return Ok(new ResponseModel
            {
                FileBytes = zipBytes,
                ErrorMessage = errorLogContent,
                ContentType = "application/zip"
            });
        }

        private void DeleteFiles(string? uploadsPath)
        {
            if (string.IsNullOrWhiteSpace(uploadsPath) || !Directory.Exists(uploadsPath))
                return;

            // Schedule cleanup of the directory after returning the file
            Task.Run(() =>
            {
                try
                {
                    Directory.Delete(uploadsPath, true);
                }
                catch (Exception ex)
                {
                    LoggerManager.LogError($"Failed to delete temporary directory '{uploadsPath}': {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Releases the resources used by the current instance.
        /// </summary>
        internal void Dispose()
        {
            this._csvFilePath = null;
            this._errorLogPath = null;
            this._jsonFilePath = null;
            this._rdlFilePath = null;
            this._wordFilePath = null;
            this._errorContent = null;
            this._endTime = null;
        }

        #endregion
    }

    public class ResponseModel
    {
        public byte[]? FileBytes { get; set; }
        public string? ErrorMessage { get; set; }
        public string? ContentType { get; set; }
    }
}
