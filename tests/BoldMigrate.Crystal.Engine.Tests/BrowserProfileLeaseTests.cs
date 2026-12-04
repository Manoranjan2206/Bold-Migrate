using System;
using System.IO;
using BoldReports.Convertor.CrystalReportToSSRS.Snapshots;
using Xunit;

namespace BoldReports.Convertor.CrystalReportToSSRS.Tests
{
    /// <summary>
    /// The headless browser profile used to be keyed on the random debug port and deleted afterwards, so every
    /// report re-downloaded Bold's CDN bundle. Profiles are now reused, which means two conversions running at
    /// once must not be handed the same one: Chromium refuses to start against a user-data-dir another live
    /// process holds.
    /// </summary>
    public class BrowserProfileLeaseTests
    {
        [Fact]
        public void ConcurrentLeases_GetDifferentProfiles()
        {
            using (HostedDesigner.ProfileLease first = HostedDesigner.ProfileLease.Acquire())
            using (HostedDesigner.ProfileLease second = HostedDesigner.ProfileLease.Acquire())
            {
                Assert.NotEqual(first.Path, second.Path);
                Assert.True(Directory.Exists(first.Path));
                Assert.True(Directory.Exists(second.Path));
            }
        }

        [Fact]
        public void AReleasedProfileIsKeptAndHandedBackWarm()
        {
            string path;
            using (HostedDesigner.ProfileLease lease = HostedDesigner.ProfileLease.Acquire())
            {
                path = lease.Path;
                File.WriteAllText(Path.Combine(path, "cached-bundle.js"), "// pretend CDN cache");
            }

            // The point of reuse: the cache survives the conversion that created it.
            Assert.True(File.Exists(Path.Combine(path, "cached-bundle.js")));

            using (HostedDesigner.ProfileLease again = HostedDesigner.ProfileLease.Acquire())
            {
                Assert.Equal(path, again.Path);
                Assert.True(again.Reused);
                again.Discard();
            }

            Assert.False(Directory.Exists(path));
        }

        [Fact]
        public void Wipe_EmptiesTheProfileButKeepsTheClaim()
        {
            using (HostedDesigner.ProfileLease lease = HostedDesigner.ProfileLease.Acquire())
            {
                string marker = Path.Combine(lease.Path, "damaged-cache.js");
                File.WriteAllText(marker, "<!doctype html>");

                lease.Wipe();

                Assert.True(Directory.Exists(lease.Path));
                Assert.False(File.Exists(marker));
                Assert.False(lease.Reused);
                lease.Discard();
            }
        }
    }
}
