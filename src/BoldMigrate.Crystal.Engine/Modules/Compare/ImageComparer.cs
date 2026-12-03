using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace BoldReports.Convertor.CrystalReportToSSRS.Compare
{
    internal sealed class ImageComparison
    {
        /// <summary>F1 of the two images' ink: 1 when every inked pixel of each has ink of the other within the radius.</summary>
        public double Score;

        /// <summary>Share of the Crystal image's ink found in the RDL image, and the other way round.</summary>
        public double CrystalFound, RdlFound;
        public string Diff;

        /// <summary>The most a strip of the second image was moved up or down to meet the first (rounding drift).</summary>
        public int Drift;
    }

    /// <summary>
    /// Compares two snapshots by their ink (every pixel that is not near-white). An inked pixel matches when the other
    /// image has ink within <c>radius</c> pixels, which absorbs anti-aliasing and the small shifts between two
    /// engines' font rasterising. The diff image shows ink only in the first image red, only in the second blue,
    /// and shared ink grey.
    /// </summary>
    internal static class ImageComparer
    {
        public static ImageComparison Compare(string first, string second, string diffPng, int radius = 2, bool alignStrips = false)
        {
            using (var a = new Bitmap(first))
            using (var b = new Bitmap(second))
            {
                int width = Math.Max(a.Width, b.Width), height = Math.Max(a.Height, b.Height);
                bool[] inkA = Ink(a, width, height), inkB = Ink(b, width, height);
                bool[] nearA = Dilate(inkA, width, height, radius);
                ImageComparison result = Score(inkA, nearA, inkB, width, height, radius, out bool[] nearB);
                bool[] shownB = inkB;
                if (alignStrips)
                {
                    // Alignment only counts when it brings the pages closer.
                    foreach (bool sequence in new[] { false, true })
                    {
                        bool[] aligned = sequence ? AlignSequence(inkA, inkB, width, height, out int drift) : AlignStrips(inkA, inkB, width, height, out drift);
                        ImageComparison alignedResult = Score(inkA, nearA, aligned, width, height, radius, out bool[] nearAligned);
                        if (alignedResult.Score > result.Score)
                        {
                            alignedResult.Drift = drift;
                            result = alignedResult;
                            shownB = aligned;
                            nearB = nearAligned;
                        }
                    }
                }
                result.Diff = diffPng;
                if (diffPng != null)
                {
                    WriteDiff(diffPng, width, height, inkA, shownB, nearA, nearB);
                }
                return result;
            }
        }

        static ImageComparison Score(bool[] inkA, bool[] nearA, bool[] inkB, int width, int height, int radius, out bool[] nearB)
        {
            nearB = Dilate(inkB, width, height, radius);
            long countA = 0, countB = 0, foundA = 0, foundB = 0;
            for (int i = 0; i < inkA.Length; i++)
            {
                if (inkA[i])
                {
                    countA++;
                    if (nearB[i]) foundA++;
                }
                if (inkB[i])
                {
                    countB++;
                    if (nearA[i]) foundB++;
                }
            }
            double pa = countA == 0 ? (countB == 0 ? 1 : 0) : (double)foundA / countA;
            double pb = countB == 0 ? (countA == 0 ? 1 : 0) : (double)foundB / countB;
            return new ImageComparison { CrystalFound = pa, RdlFound = pb, Score = pa + pb == 0 ? 0 : 2 * pa * pb / (pa + pb) };
        }

        /// <summary>
        /// Two engines rounding row heights differently let a page's content drift down a little more with every row.
        /// The pages are cut into horizontal strips of ink (separated by blank rows); when both have as many strips,
        /// each strip of the second is moved to the top of its counterpart, as long as the drift grows by at most
        /// <see cref="MaxStep"/> pixels from one strip to the next (a section out of place still shows as a difference),
        /// and the first strip of a page starts at most <see cref="MaxFirst"/> pixels away.
        /// </summary>
        static bool[] AlignStrips(bool[] inkA, bool[] inkB, int width, int height, out int drift)
        {
            drift = 0;
            List<(int top, int bottom)> a = Strips(inkA, width, height), b = Strips(inkB, width, height);
            if (a.Count == 0 || a.Count != b.Count)
            {
                return inkB;
            }
            var aligned = new bool[inkB.Length];
            int previous = 0;
            for (int i = 0; i < a.Count; i++)
            {
                int offset = b[i].top - a[i].top;
                // The first strip of a page may start lower by a row that rounding pushed over from the page before.
                if (Math.Abs(offset - previous) > (i == 0 ? MaxFirst : MaxStep))
                {
                    offset = 0;
                }
                else
                {
                    previous = offset;
                    drift = Math.Max(drift, Math.Abs(offset));
                }
                for (int y = b[i].top; y <= b[i].bottom; y++)
                {
                    int target = y - offset;
                    if (target >= 0 && target < height)
                    {
                        Array.Copy(inkB, y * width, aligned, target * width, width);
                    }
                }
            }
            return aligned;
        }

        const int MaxStep = 6;
        const int MaxFirst = 24;

        /// <summary>
        /// When the engines break pages at different records, a page starts or ends a record earlier, and the strips
        /// no longer pair up one to one. The strips are then matched in order, as a diff matches lines: a strip pairs
        /// with one of similar height and horizontal ink profile within <see cref="MaxShift"/> pixels, keeping the most
        /// matched ink; each matched strip of the second image moves onto its counterpart. A strip without a match (the
        /// record only one page holds) stays where it is and counts as a difference.
        /// </summary>
        static bool[] AlignSequence(bool[] inkA, bool[] inkB, int width, int height, out int drift)
        {
            drift = 0;
            List<(int top, int bottom)> a = Strips(inkA, width, height, 2), b = Strips(inkB, width, height, 2);
            if (a.Count == 0 || b.Count == 0)
            {
                return inkB;
            }
            double[][] pa = a.Select(s => Profile(inkA, width, s)).ToArray(), pb = b.Select(s => Profile(inkB, width, s)).ToArray();
            double[] weightA = a.Select(s => (double)(s.bottom - s.top + 1)).ToArray();
            double Match(int i, int j)
            {
                int ha = a[i].bottom - a[i].top + 1, hb = b[j].bottom - b[j].top + 1;
                if (Math.Abs(b[j].top - a[i].top) > MaxShift || Math.Abs(ha - hb) > Math.Max(4, ha / 4))
                {
                    return 0;
                }
                double distance = 0;
                for (int k = 0; k < Bins; k++)
                {
                    distance += Math.Abs(pa[i][k] - pb[j][k]);
                }
                double similarity = 1 - distance / 2;
                return similarity < 0.7 ? 0 : similarity * weightA[i];
            }
            // Weighted longest common subsequence of the strips.
            var best = new double[a.Count + 1, b.Count + 1];
            for (int i = a.Count - 1; i >= 0; i--)
            {
                for (int j = b.Count - 1; j >= 0; j--)
                {
                    double m = Match(i, j);
                    best[i, j] = Math.Max(Math.Max(best[i + 1, j], best[i, j + 1]), m > 0 ? m + best[i + 1, j + 1] : 0);
                }
            }
            var aligned = new bool[inkB.Length];
            var moved = new bool[b.Count];
            for (int i = 0, j = 0; i < a.Count && j < b.Count;)
            {
                double m = Match(i, j);
                if (m > 0 && Math.Abs(best[i, j] - (m + best[i + 1, j + 1])) < 1e-9)
                {
                    int offset = b[j].top - a[i].top;
                    drift = Math.Max(drift, Math.Abs(offset));
                    Move(inkB, aligned, width, height, b[j], offset);
                    moved[j] = true;
                    i++;
                    j++;
                }
                else if (Math.Abs(best[i, j] - best[i + 1, j]) < 1e-9)
                {
                    i++;
                }
                else
                {
                    j++;
                }
            }
            for (int j = 0; j < b.Count; j++)
            {
                if (!moved[j])
                {
                    Move(inkB, aligned, width, height, b[j], 0);
                }
            }
            return aligned;
        }

        const int MaxShift = 240;
        const int Bins = 48;

        static void Move(bool[] source, bool[] target, int width, int height, (int top, int bottom) strip, int offset)
        {
            for (int y = strip.top; y <= strip.bottom; y++)
            {
                int to = y - offset;
                if (to >= 0 && to < height)
                {
                    for (int x = 0, from = y * width, at = to * width; x < width; x++)
                    {
                        target[at + x] |= source[from + x];
                    }
                }
            }
        }

        /// <summary>A strip's ink across the page in <see cref="Bins"/> columns, as shares of its ink.</summary>
        static double[] Profile(bool[] ink, int width, (int top, int bottom) strip)
        {
            var bins = new double[Bins];
            double total = 0;
            for (int y = strip.top; y <= strip.bottom; y++)
            {
                for (int x = 0, row = y * width; x < width; x++)
                {
                    if (ink[row + x])
                    {
                        bins[Math.Min(Bins - 1, x * Bins / width)]++;
                        total++;
                    }
                }
            }
            for (int k = 0; k < Bins && total > 0; k++)
            {
                bins[k] /= total;
            }
            return bins;
        }

        static List<(int top, int bottom)> Strips(bool[] ink, int width, int height, int gap = 10)
        {
            var strips = new List<(int, int)>();
            int start = -1, lastInk = -10;
            for (int y = 0; y < height; y++)
            {
                bool any = false;
                for (int x = 0, row = y * width; x < width; x++)
                {
                    if (ink[row + x])
                    {
                        any = true;
                        break;
                    }
                }
                if (!any)
                {
                    continue;
                }
                if (start < 0)
                {
                    start = y;
                }
                else if (y - lastInk > gap)
                {
                    strips.Add((start, lastInk));
                    start = y;
                }
                lastInk = y;
            }
            if (start >= 0)
            {
                strips.Add((start, lastInk));
            }
            return strips;
        }

        static bool[] Ink(Bitmap bitmap, int width, int height)
        {
            var ink = new bool[width * height];
            using (var copy = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(copy))
                {
                    g.Clear(Color.White);
                    g.DrawImage(bitmap, 0, 0, bitmap.Width, bitmap.Height);
                }
                BitmapData data = copy.LockBits(new Rectangle(0, 0, copy.Width, copy.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    var bytes = new byte[data.Stride * copy.Height];
                    Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                    for (int y = 0; y < copy.Height; y++)
                    {
                        int row = y * data.Stride;
                        for (int x = 0; x < copy.Width; x++)
                        {
                            int p = row + x * 3;
                            int luminance = (bytes[p] * 114 + bytes[p + 1] * 587 + bytes[p + 2] * 299) / 1000;
                            ink[y * width + x] = luminance < 235;
                        }
                    }
                }
                finally
                {
                    copy.UnlockBits(data);
                }
            }
            return ink;
        }

        /// <summary>Square dilation by <paramref name="radius"/>, separable (rows, then columns).</summary>
        static bool[] Dilate(bool[] ink, int width, int height, int radius)
        {
            var rows = new bool[ink.Length];
            for (int y = 0; y < height; y++)
            {
                int count = 0, start = y * width;
                for (int x = 0; x < width + radius; x++)
                {
                    if (x < width && ink[start + x]) count++;
                    if (x - 2 * radius - 1 >= 0 && ink[start + x - 2 * radius - 1]) count--;
                    int target = x - radius;
                    if (target >= 0 && target < width) rows[start + target] = count > 0;
                }
            }
            var result = new bool[ink.Length];
            for (int x = 0; x < width; x++)
            {
                int count = 0;
                for (int y = 0; y < height + radius; y++)
                {
                    if (y < height && rows[y * width + x]) count++;
                    if (y - 2 * radius - 1 >= 0 && rows[(y - 2 * radius - 1) * width + x]) count--;
                    int target = y - radius;
                    if (target >= 0 && target < height) result[target * width + x] = count > 0;
                }
            }
            return result;
        }

        static void WriteDiff(string png, int width, int height, bool[] inkA, bool[] inkB, bool[] nearA, bool[] nearB)
        {
            using (var diff = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                BitmapData data = diff.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                var bytes = new byte[data.Stride * height];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * width + x, p = y * data.Stride + x * 3;
                        byte r = 255, g = 255, b = 255;
                        if (inkA[i] && !nearB[i]) { r = 225; g = 20; b = 20; }
                        else if (inkB[i] && !nearA[i]) { r = 20; g = 90; b = 235; }
                        else if (inkA[i] || inkB[i]) { r = 150; g = 150; b = 150; }
                        bytes[p] = b;
                        bytes[p + 1] = g;
                        bytes[p + 2] = r;
                    }
                }
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
                diff.UnlockBits(data);
                diff.Save(png, ImageFormat.Png);
            }
        }
    }
}
