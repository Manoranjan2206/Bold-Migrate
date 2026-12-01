---
layout: post
title: Install Crystal Reports to SSRS Converter | Bold Reports
description: Download the Bold Reports Crystal Reports to SSRS Converter and install it with the online sign-in flow or the offline unlock key file flow.
keywords: install crystal reports to SSRS converter, download crystal reports converter, crystal reports converter offline install, unlock key file, Bold Reports converter utility
platform: bold-reports
documentation: ug
---

# Download and Installation of Crystal Report to SSRS Converter

To install the Crystal Reports to SSRS Converter, download the installer from your Bold Reports® account, run it, and unlock the setup by signing in (online installation) or by uploading an unlock key file (offline installation). Before you begin, confirm your machine meets the [prerequisites](../prerequisites/), including the Crystal Reports runtime and .NET Framework 4.8.

## How do I download the Crystal Reports to SSRS Converter?

Download the converter from the **Crystal Reports to SSRS Converter** tab on the Bold Reports® downloads page.

1. Go to the [Crystal to SSRS utility](https://www.boldreports.com/account/downloads?tab=crystal-beta) download page.
2. After you sign in, you are redirected to the Downloads page. Navigate to the **Crystal Reports to SSRS Converter** tab.

   ![Crystal Reports to SSRS Converter tab on the Bold Reports® downloads page](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/crystal-report-to-ssrs-tab.png)

3. Click the download button to download the Bold Reports® Crystal Reports to SSRS Converter EXE file.

## How do I install the converter online?

The online installation unlocks the setup with your registered Bold Reports® account, so the machine needs an internet connection.

1. Once the setup is downloaded, run the installer from the saved location by double-clicking the EXE file. The setup extracts the installation files.

   ![Setup extracting the Crystal Reports to SSRS Converter installation files](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/setup-extraction.png)

2. Sign in with your registered email address to unlock the setup.

   ![Login to install tab in the Crystal Reports to SSRS Converter installer](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/crystal-report-to-ssrs-online.png)

3. Accept the license agreement for the Crystal Reports to SSRS Converter by clicking `License Terms and Conditions`.
4. Choose the location where you would like to install the Crystal Reports to SSRS Converter. To create a Start Menu group and a desktop shortcut, select those options. Otherwise, clear them and click `Next`.

   ![Install Settings page with the installation location and shortcut options](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/install-settings.png)

5. Before installation, review the SAP Crystal Reports runtime requirements and click `Install`. The installer then checks whether the required package is installed on the system.

   ![Prerequisites page listing the SAP Crystal Reports runtime requirements](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/prerequisites.png)

6. If the installer detects that the required runtime package is not installed, a validation error message is displayed. Use the provided download `link` to download and install the required package that matches your system architecture, and then click `Retry` to continue the installation.

   ![Crystal Runtime Package Not Found validation error in the installer](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/runtime-validation-error.png)

7. After the prerequisite validation succeeds, the installation process starts.

   ![Crystal Reports to SSRS Converter installation progress](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/installing-progress.png)

8. After the installation completes successfully, click `Reveal in Explorer` to open the installation directory. You can find the converter executables there.

   ![Installation complete page of the Crystal Reports to SSRS Converter](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/installation-complete.png)

## How do I install the converter offline?

The offline installation unlocks the setup with an unlock key file that you download from your Bold Reports® account, so the installer does not need to sign in.

1. Run the installer to launch the setup wizard.
2. Select the `Offline install` tab. If you do not already have an unlock key file, go to the Bold Reports® [downloads](https://www.boldreports.com/account/downloads?tab=crystal-beta) page.
3. Under the Downloads & Keys tab, click `Claim License Key`.

   ![Claim License Key option in the Downloads & Keys menu](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/claim-license-key.png)

4. Click `Download Unlock Key File` in the Claim License Key page to download the unlock key file.

   ![Download Unlock Key File option on the Claim License Key page](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/license-download.png)

5. To unlock the setup, upload the downloaded `.lic` file, select the license terms and conditions checkbox, and click `Next`.

   ![Offline install tab in the Crystal Reports to SSRS Converter installer](/embedded-reporting/assets/converter-utility/images/crystal-report-to-ssrs-converter/crystal-report-to-ssrs-offline.png)

6. Follow steps **3 to 8** in [How do I install the converter online?](#how-do-i-install-the-converter-online)

## What is in the installation folder?

| File or folder | Purpose |
|---|---|
| `CrystalReportToSSRSConverter.exe` | The converter for the 64-bit (x64) Crystal Reports runtime. |
| `CrystalReportToSSRSConverter.x86.exe` | The converter for the 32-bit (x86) Crystal Reports runtime. |
| `.env` | The keys file, in JSON: your Bold Reports® license key (`licenseKey`) and whether it is an offline key (`isOfflineKey`). |
| `Dependencies` | The libraries and tools the converter uses. |
| `Logs` | The log file of each run (created on the first run). |

When the converter starts, it validates the license key in `.env`. If the **Configuration** section of the console shows the Bold Reports® license as **Not found** or **Not accepted**, open `.env` in a text editor, check your key in `licenseKey` (and set `isOfflineKey` to `true` for an offline key), and run the converter again. Keep `.env` private: it holds your keys.

```json
{
  "licenseKey": "<your license key>",
  "isOfflineKey": false
}
```

## Next step

After installation completes, continue to [Getting Started](../getting-started/) to launch the converter and run your first bulk or single-file conversion.

## See also

- [Prerequisites](../prerequisites/) - System requirements for running the converter.
- [Migration Guide](../migration-guide/) - What converts, how it converts, and what to review.
- [How to convert Crystal Reports to RDL for Bold Reports®](../../../faq/how-to-convert-crystal-reports-to-rdl-for-bold-reports/) - Other ways to move Crystal Reports to RDL.
