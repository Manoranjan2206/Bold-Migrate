## 1. Web project

- [ ] 1.1 Create `web/RptToRdl.Web.csproj` (net8.0, `RollForward=LatestMajor`), `Program.cs`, appsettings and launch settings bound to localhost
- [ ] 1.2 `UploadPath`: check and resolve each uploaded name under the job's input folder
- [ ] 1.3 `JobStore`: create jobs, resolve a job only from a GUID, list the output files
- [ ] 1.4 `ConverterRunner`: start the console with `"<input>" --out "<output>"`, capture output, one run at a time
- [ ] 1.5 `ConversionController`: `POST /convert`, `GET /jobs/{id}`, `GET /jobs/{id}/download`, `GET /jobs/{id}/summary`
- [ ] 1.6 The page: file and folder inputs, progress, result, download links (Bootstrap 5, plain JavaScript)

## 2. Tests

- [ ] 2.1 `tests/RptToRdl.Web.Tests` (xUnit, net8.0): upload names, job ids, the runner with a stand-in executable, the endpoints, the page, localhost binding

## 3. Docs

- [ ] 3.1 `AGENTS.md`, the root `README.md` and `docs/RPT-to-RDL-Converter.md`: how to run the page and what it does
