## Purpose

Convert Crystal `.rpt` files to RDL from a local web page that runs the console converter, for one user on their own
Windows machine.

## ADDED Requirements

### Requirement: Choose reports as files or as a folder
The page SHALL accept several `.rpt` files, or a folder chosen with the browser's folder picker. A folder upload SHALL
keep its subfolders.

#### Scenario: Several files
- **WHEN** the user chooses `A.rpt` and `B.rpt` and presses Convert
- **THEN** both files SHALL be saved in the job's input folder and converted in one run

#### Scenario: A folder with subfolders
- **WHEN** the user chooses a folder that holds `Sales/Monthly.rpt`
- **THEN** the file SHALL be saved as `Sales\Monthly.rpt` under the job's input folder, so the console's output keeps
  the same subfolder

### Requirement: Reject unsafe or unexpected uploads
The page SHALL reject a request when any uploaded name does not end in `.rpt`, holds a `..` segment, is rooted, holds a
drive letter or holds characters invalid in a Windows file name. The page SHALL write nothing for a rejected request.

#### Scenario: Path traversal
- **WHEN** an uploaded name is `../../evil.rpt`
- **THEN** the response SHALL be 400 and no file SHALL be written

#### Scenario: Not a report
- **WHEN** an uploaded name is `notes.txt`
- **THEN** the response SHALL be 400

### Requirement: Run the console converter unchanged
For each job the page SHALL start the configured console executable with the arguments `"<input folder>" --out
"<output folder>"`, with standard input closed, and capture its standard output and error. Only one conversion SHALL run
at a time.

#### Scenario: The converter is not built
- **WHEN** the configured executable does not exist
- **THEN** the job SHALL end as Failed with a message that names `build-source.bat`

### Requirement: Show progress and offer the result
The page SHALL show the job's state (Queued, Running, Finished, Failed) and the console's output lines while it runs.
When the job ends it SHALL offer a zip of the output folder and the `summary.html` the console wrote.

#### Scenario: Unknown job
- **WHEN** a request names a job id that is not a GUID or is not known
- **THEN** the response SHALL be 404

### Requirement: Stay local
The page SHALL listen on localhost only and SHALL keep job files outside the web root.

#### Scenario: Static files
- **WHEN** a job has written its output
- **THEN** its files SHALL be reachable only through the download and summary endpoints, not as static files
