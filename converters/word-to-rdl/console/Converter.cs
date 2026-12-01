namespace WordToRDL
{
    using System.IO;
    using System;

    internal class Converter
    {
        static void Main(string[] args) 
        {
            if (args.Length < 2)
            {
                Console.WriteLine("\nYou need to give the word document file as input to convert to RDL. Kindly check the below command.\n");
                Console.WriteLine("Usage: WordToRDL <WordFilePath> <TargetPathToSaveRDL>\n");
                return;
            }
            else
            {
                string wordFilePath = args[0];
                string fileName = Path.GetFileNameWithoutExtension(wordFilePath);
                string targetPath = args[1];
                string dataProvider = string.Empty;
                string connectionString = string.Empty;
                string csvFilePath = string.Empty;
                bool isDBPresent = false;
                bool check = false;

                if (args.Length > 2 && (args[2] == "CSV" || args[2] == "ODBC" || args[2] == "OLEDB"))
                {
                    dataProvider = args[2];
                    if (args[3] != null && args[4] != null)
                    {
                        connectionString = args[3];
                        csvFilePath = args[4];
                    }
                    else
                    {
                        DisplayHelp();
                        check = true;
                    }
                }
                else if (args.Length == 2)
                {
                    isDBPresent = false;
                }
                else
                {
                    DisplayHelp();
                    check = true;
                }

                if (check) { return; }

                try
                {
                    RDLHelper rdlHelper = new RDLHelper();
                    using (Stream reportDefStream = rdlHelper.ConvertToRDL(wordFilePath, dataProvider, connectionString, csvFilePath, isDBPresent))
                    {
                        if (reportDefStream != null)
                        {
                            Console.WriteLine("\nThe given word document is converted to RDL successfully.\n");
                        }

                        if (reportDefStream == null)
                        {
                            Console.WriteLine("\nThe given word document is not converted to RDL. Kindly check the given word document.\n");
                        }

                        using (FileStream fileStream = new FileStream(targetPath + @"\" + fileName + ".rdl", FileMode.Create))
                        {
                            reportDefStream.CopyTo(fileStream);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LoggerManager.ConfigureLogging();
                    LoggerManager.Log.Error("The given target directory is not found." + ex.Message);
                    Console.WriteLine("\nKinndly check the error log in this location. \n" + AppDomain.CurrentDomain.BaseDirectory);
                }
            }
        }

        static void DisplayHelp()
        {
            Console.WriteLine("\nSome of the parameters are missing. Kindly give the command as mentioned below\n");
            Console.WriteLine("Usage: WordToRDL <WordFilePath> <TargetPath> <DataProvider> <ConnectionString> <CSVFilePath>\n");
            Console.WriteLine("[Note: If you give DataProvider value as CSV, then ConnectionString is not required]\n");
        }
    }
}
