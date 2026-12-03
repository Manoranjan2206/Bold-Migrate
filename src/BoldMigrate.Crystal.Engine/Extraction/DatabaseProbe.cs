using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using Microsoft.Win32;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Fast answers to "is this database there?", so a conversion does not sit through the connection timeouts of a
    /// database that is not on this machine. Crystal waits the connection's own timeout (often 15 s) on every table
    /// and every call that needs the database (the generated SQL, the preview's connectivity test), and SQL Server
    /// LocalDB, when it is not installed, takes 15 s to say so on each connection. A SQL Server is asked once per
    /// process, with a short timeout; LocalDB is looked up in the registry.
    /// </summary>
    public static class DatabaseProbe
    {
        /// <summary>How long a SQL Server is given to answer.</summary>
        public const int Seconds = 3;

        static readonly ConcurrentDictionary<string, bool> Answered = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        static readonly Lazy<bool> LocalDb = new Lazy<bool>(FindLocalDb);

        /// <summary>
        /// The SQL Server a Crystal connection reads, from its logon properties (keys as Crystal names them: Provider,
        /// Data Source, Server, Driver...), or null when it is another kind of database or the server is not named
        /// (an ODBC DSN, Oracle, a file database): those are not probed.
        /// </summary>
        public static string SqlServer(IDictionary<string, string> logon)
        {
            string Get(string key) => logon.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                                                                 p.Key.EndsWith("." + key, StringComparison.OrdinalIgnoreCase)).Value?.Trim();
            string provider = Get("Provider") ?? string.Empty;
            string driver = Get("Driver") ?? string.Empty;
            bool sqlServer = provider.StartsWith("SQLOLEDB", StringComparison.OrdinalIgnoreCase) ||
                             provider.StartsWith("SQLNCLI", StringComparison.OrdinalIgnoreCase) ||
                             provider.StartsWith("MSOLEDBSQL", StringComparison.OrdinalIgnoreCase) ||
                             driver.IndexOf("SQL Server", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!sqlServer)
            {
                return null;
            }
            string server = Get("Data Source") ?? Get("Server");
            return string.IsNullOrEmpty(server) ? null : server;
        }

        /// <summary>
        /// True when the SQL Server answers within <see cref="Seconds"/>: it accepted the connection, or refused the
        /// logon or the database (it is there, Crystal may still log on with the report's own credentials). False when
        /// it was not found or did not answer in time. Asked once per server per process.
        /// </summary>
        public static bool Answers(string server) => Answered.GetOrAdd(server, Ask);

        /// <summary>
        /// The servers of <paramref name="servers"/> (null: not a probed SQL Server) that did not answer, when no
        /// connection of the list can be reached; null when any of them answered or one is not a SQL Server (unknown).
        /// </summary>
        public static string NoneAnswers(IEnumerable<string> servers)
        {
            List<string> list = servers.ToList();
            if (list.Count == 0 || list.Any(s => s == null))
            {
                return null;
            }
            List<string> distinct = list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return distinct.Any(Answers) ? null : string.Join(", ", distinct);
        }

        static bool Ask(string server)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = server, InitialCatalog = "master", IntegratedSecurity = true, ConnectTimeout = Seconds, Pooling = false,
            };
            try
            {
                using (var connection = new SqlConnection(builder.ConnectionString))
                {
                    connection.Open();
                }
                return true;
            }
            catch (SqlException ex)
            {
                // Class 20 and above, and these numbers, are "no server there": a network error (2, 53, 40, 10060, 10061,
                // 11001, 11004), the instance not found (26, -1), the timeout (-2). A logon or database refusal is an answer.
                int[] unreachable = { -2, -1, 2, 26, 40, 53, 10060, 10061, 11001, 11004 };
                return !(ex.Class >= 20 || unreachable.Contains(ex.Number));
            }
            catch (Exception)
            {
                // A server name SqlClient cannot use: unknown, so it is not taken as missing.
                return true;
            }
        }

        /// <summary>True when SQL Server LocalDB (which the previews' sample and CSV data are loaded into) is installed.</summary>
        public static bool LocalDbInstalled => LocalDb.Value;

        static bool FindLocalDb()
        {
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey versions = root.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions"))
                    {
                        if (versions != null && versions.GetSubKeyNames().Length > 0)
                        {
                            return true;
                        }
                    }
                }
                catch (Exception)
                {
                    // An unreadable registry view: try the other one.
                }
            }
            return false;
        }
    }
}
