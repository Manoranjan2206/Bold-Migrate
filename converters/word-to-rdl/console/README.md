# word-to-rdl-converter

## Description

The Word to RDL Converter is a tool designed to transform Microsoft Word documents into Report Definition Language (RDL) files. This sample application demonstrates how to extract content from Word documents, including text, and formatting, and convert it into the RDL format.

## Utility Run Procedure

### Step-by-Step Instructions

1. **Download the Executable**
   - Download the `WordToRDL.zip` file and extract it.

2. **Open the Terminal and Run the Command**
   - Use the following command format to run the utility:
      ```shell
      WordToRDL.exe <input-doc-file-path> <target-folder-path-to-save-rdl>
      ```
### Example Command
```shell
WordToRdl.exe 'D:\WordToRdl\Example.doc' 'D:\WordToRdl\ConvertedRDLFiles'
```

## Advanced Options

We can also configure datasource and dataset while converting the word document file to RDL.

Use the following command format to run the utility by configuring datasource and dataset:
```shell
WordToRDL.exe <input-doc-file-path> <target-folder-path-to-save-rdl> <data-provider> <connection-string> <database-file-path>
```

| Parameter | Description | Example | Mandatory / Optional | Usage |
| --- | --- | --- | --- | --- |
| `input-doc-file-path` | Path to the Word document template file. | `D:\WordToRdl\Example.doc` | Mandatory | Specify the full path to the Word document you want to convert. |
| `target-path-to-save-rdl` | Path to the save RDL file. | `D:\WordToRdl` <br> Note: If not specified the RDL will be saved in the same location where EXE file is present. | Optional | Specify the full path to save the RDL is specified path. |
| `data-provider` | The type of data provider used to connect to the data source. | **Possible Values** <br> - `CSV`: Use this value if your data is in a CSV file. <br> - `ODBC`: Use this value if you are connecting to a data source using an ODBC connection. <br> - `OLEDB`: Use this value if you are connecting to a data source using an OLEDB connection. | Optional | Select the appropriate data provider based on your data source. |
| `connection-string` | Connection string for the data provider. | **Example for ODBC:** `Dsn=WordToRDL` <br> **Example for CSV:** <br> `N/A` (Not needed for CSV data provider) | Mandatory (only if we choose data provider as ODBC / OLEDB) | Provide the connection string details required to access your data source. |
| `db-file-path` | File name used to get the data from the provider. | `C:\Data\Example.csv` | Mandatory (only if we choose data provider) | Specify the full path to the CSV file if using `CSV` as the data provider. For `ODBC` or `OLEDB`, this parameter should be relevant to the data provider requirements. |

### Example Command

Note: This example uses an ODBC connection. Ensure that you have created the necessary ODBC connection to the location where the CSV file is stored.

```shell
WordToRDL.exe 'D:\WordToRdl\Example.doc' 'D:\WordToRdl\ConvertedRDLFiles' ODBC Dsn=WordToRDL 'D:\WordToRdl\Example.csv'
``` 
