## Context

The conversion depends on the Crystal Reports runtime, which is native, Windows-only and bitness-specific. The console
already checks the bitness, validates the license, runs the eight phases and writes the output folder. Running the
engine inside a web process would mean a net48 host, the bitness check, the license and the recovery child processes
all over again.

## Goals / Non-Goals

**Goals:** a local page that turns several `.rpt` files or a folder into the console's normal output, with progress
and a download.

**Non-Goals:** sign-in, several users, a hosted or Linux deployment, an AI switch (the console holds the assistant back
for this release), and any change to the console's flow or output.

## Decisions

1. **Start the console as a child process.** The page saves the upload, then runs
   `CrystalReportToSSRSConverter.exe "<input>" --out "<output>"`. The console's own checks (bitness, license, tools)
   then apply unchanged. Because standard output is redirected, the console prints plain lines rather than its live
   table. The page shows those lines as they arrive.
   *Alternative:* reference the engine from the page. Rejected: it would duplicate the console's proving flow (phases
   1-8), which lives in the console, not the engine.
2. **net8.0 with `RollForward=LatestMajor`**, like `tools/BoldDesignerHost`. The page does not load Crystal, so it can
   use a current runtime.
3. **Job folders outside `wwwroot`:** `%LOCALAPPDATA%\RptToRdlWeb\jobs\<guid>\input` and `\output`. Downloads go
   through the controller, never through static files. The job id must parse as a GUID before any path is built.
4. **Upload names are checked, not trusted.** A folder upload sends relative paths such as `Sales/Monthly.rpt`. Each
   segment must be a plain file or folder name: no `..`, no rooted path, no drive letter, no invalid characters. The
   name must end in `.rpt`. The resolved path must stay inside the job's input folder.
5. **One conversion at a time** (a semaphore). The console starts Crystal and a headless browser, so parallel runs on
   one machine would compete for the same resources.
6. **Localhost only.** Kestrel binds to `http://localhost:5180`. There is no sign-in, so the page must not be reachable
   from other machines.
7. **Progress by polling.** The page polls `GET /jobs/<id>` once a second with plain JavaScript (the repo's design
   system rules out a framework).

## Risks / Trade-offs

- The console's plain-line output is meant for logs, not people. It is still the console's own wording, and the
  verdict detail is in `summary.html`.
- Job folders are not cleaned up automatically. A single user can delete `%LOCALAPPDATA%\RptToRdlWeb\jobs`. Cleanup
  can be added later if the folder grows.
- A real conversion through the page can only be tested where the Crystal runtime is installed.
