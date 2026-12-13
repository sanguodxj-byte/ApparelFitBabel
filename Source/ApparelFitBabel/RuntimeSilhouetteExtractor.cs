using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ApparelFitBabel
{
    /// <summary>
    /// Pure-numeric runtime silhouette &amp; garment geometry extractor.
    /// Reads GPU textures via temporary RenderTextures (supporting non-readable DDS/BC7 textures)
    /// and outputs ONLY compact 25-row normalized numeric silhouettes and garment cut/hem metadata.
    /// Zero upstream pixel or image data is ever saved or exported.
    /// </summary>
    public static class RuntimeSilhouetteExtractor
    {
        public const int SampleCount = 25;
        public const int LegSampleCount = 9;
        private const int MaxReadbackDim = 256;

        private static readonly HashSet<string> KnownLeglessBeanRaces = new(StringComparer.OrdinalIgnoreCase)
        {
            "Human", "Ratkin", "Ratkin_Su", "Rabbie", "MNRace", "Alien_Cinder"
        };

        private static readonly string[] NonTorsoSubstrings =
        {
            "backpack", "backbag", "backbow", "headband", "headdress", "headwear",
            "headset", "headbond", "headcloth", "dollhead", "fengguan", "mianguan",
            "melonik", "eyepatch", "monocle", "respirator", "goggle", "glasses",
            "visor", "helmet", "tiara", "bandana", "muzzle", "gagball", "neckbell",
            "necklace", "choker", "pendant", "muffler", "quiver", "gunlink",
            "sandevistan", "targeter", "biomutationlance", "bandolier", "sachet",
            "grenade", "accumulator", "bandwidth", "autoloading", "tacticalassist",
            "magnifier", "m320", "littletoy", "liitletoy", "buttplug", "gstring",
            "shibari", "milking", "shose", "stocking", "garter", "earring", "brooch",
            "talisman", "antler", "childapp", "children", "childswim"
        };

        private static readonly HashSet<string> NonTorsoTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "hat", "hats", "cap", "beret", "helm", "crown", "veil", "mask", "gag",
            "kamen", "horn", "horns", "halo", "hair", "hairpin", "ribbon", "scarf",
            "tie", "wing", "wings", "tail", "shield", "rpg", "launcher", "lance",
            "pouch", "gourd", "bottle", "booster", "ornament", "badge", "medal",
            "sticker", "card", "shoe", "shoes", "boot", "boots", "heel", "heels",
            "sock", "socks", "glove", "gloves", "paws", "thong", "bra", "bikini",
            "child", "baby", "kid"
        };

        private static readonly Regex CamelBoundaryRegex = new(@"([a-z0-9])([A-Z])", RegexOptions.Compiled);
        private static readonly Regex NonAlnumSplitRegex = new(@"[^A-Za-z0-9]+", RegexOptions.Compiled);
        private static readonly Regex CapeRegex = new(@"cape|cloak|mantle|poncho", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ArmorRegex = new(@"armor|armour|cuirass|carapace|exosuit|plate", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DressRegex = new(@"dress|robe|gown|skirt|kimono|yukata|hanfu", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CoatRegex = new(@"coat|duster|parka|trench|jacket", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Reads a Unity Texture2D's alpha channel in top-down image coordinates (row 0 = top/head, row h-1 = bottom/feet)
        /// via a temporary RenderTexture so non-readable/compressed GPU textures work safely.
        /// </summary>
        public static byte[,] ReadTextureAlphaTopDown(Texture2D tex)
        {
            if (tex == null || tex.width < 16 || tex.height < 16)
                return null;

            int w = tex.width;
            int h = tex.height;
            if (w > MaxReadbackDim || h > MaxReadbackDim)
            {
                float scale = (float)MaxReadbackDim / Math.Max(w, h);
                w = Math.Max(32, Mathf.RoundToInt(w * scale));
                h = Math.Max(32, Mathf.RoundToInt(h * scale));
            }

            RenderTexture prevActive = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D readable = null;
            try
            {
                rt.filterMode = FilterMode.Bilinear;
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;

                readable = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false, linear: true);
                readable.ReadPixels(new Rect(0, 0, w, h), 0, 0, recalculateMipMaps: false);
                Color32[] pixels = readable.GetPixels32();
                if (pixels == null || pixels.Length != w * h)
                    return null;

                var alpha = new byte[h, w];
                for (int y = 0; y < h; y++)
                {
                    int unityRow = (h - 1 - y) * w;
                    for (int x = 0; x < w; x++)
                    {
                        alpha[y, x] = pixels[unityRow + x].a;
                    }
                }
                return alpha;
            }
            catch
            {
                return null;
            }
            finally
            {
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                if (readable != null)
                {
                    UnityEngine.Object.Destroy(readable);
                }
            }
        }

        /// <summary>
        /// Computes an 8-hex-char FNV-1a geometric proportion digest (aspect ratio + quantized normalized bounding boxes).
        /// Contains zero pixel data; changes automatically if a mod redraws its body sprite proportions.
        /// </summary>
        public static string ComputeArtShapeHash(byte[,] south, byte[,] east, byte[,] north)
        {
            uint hash = 2166136261u;
            void Mix(int val)
            {
                unchecked
                {
                    hash ^= (uint)(val & 0xFF);
                    hash *= 16777619u;
                    hash ^= (uint)((val >> 8) & 0xFF);
                    hash *= 16777619u;
                }
            }

            foreach (var grid in new[] { south, east, north })
            {
                if (grid == null)
                {
                    Mix(0);
                    continue;
                }
                int h = grid.GetLength(0);
                int w = grid.GetLength(1);
                Mix(Mathf.RoundToInt((float)w / Math.Max(1, h) * 100f));

                int xMin = w, xMax = -1, yMin = h, yMax = -1, fg = 0;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        if (grid[y, x] > 24)
                        {
                            fg++;
                            if (x < xMin) xMin = x;
                            if (x > xMax) xMax = x;
                            if (y < yMin) yMin = y;
                            if (y > yMax) yMax = y;
                        }
                    }
                }
                if (xMax < xMin)
                {
                    Mix(0);
                    continue;
                }
                Mix(Mathf.RoundToInt((float)yMin / h * 200f));
                Mix(Mathf.RoundToInt((float)yMax / h * 200f));
                Mix(Mathf.RoundToInt((float)xMin / w * 200f));
                Mix(Mathf.RoundToInt((float)xMax / w * 200f));
                Mix(Mathf.RoundToInt((float)fg / (w * h) * 100f));
            }
            return hash.ToString("x8");
        }

        public static bool[,] KeepLargestComponent(byte[,] alpha, byte threshold = 24)
        {
            int h = alpha.GetLength(0);
            int w = alpha.GetLength(1);
            var visited = new bool[h, w];
            List<(int y, int x)> best = null;
            var stack = new Stack<(int y, int x)>(256);

            for (int sy = 0; sy < h; sy++)
            {
                for (int sx = 0; sx < w; sx++)
                {
                    if (alpha[sy, sx] <= threshold || visited[sy, sx])
                        continue;

                    var comp = new List<(int y, int x)>(256);
                    visited[sy, sx] = true;
                    stack.Push((sy, sx));

                    while (stack.Count > 0)
                    {
                        var (cy, cx) = stack.Pop();
                        comp.Add((cy, cx));

                        if (cy > 0 && alpha[cy - 1, cx] > threshold && !visited[cy - 1, cx])
                        {
                            visited[cy - 1, cx] = true;
                            stack.Push((cy - 1, cx));
                        }
                        if (cy + 1 < h && alpha[cy + 1, cx] > threshold && !visited[cy + 1, cx])
                        {
                            visited[cy + 1, cx] = true;
                            stack.Push((cy + 1, cx));
                        }
                        if (cx > 0 && alpha[cy, cx - 1] > threshold && !visited[cy, cx - 1])
                        {
                            visited[cy, cx - 1] = true;
                            stack.Push((cy, cx - 1));
                        }
                        if (cx + 1 < w && alpha[cy, cx + 1] > threshold && !visited[cy, cx + 1])
                        {
                            visited[cy, cx + 1] = true;
                            stack.Push((cy, cx + 1));
                        }
                    }

                    if (best == null || comp.Count > best.Count)
                        best = comp;
                }
            }

            var outMask = new bool[h, w];
            if (best != null)
            {
                for (int i = 0; i < best.Count; i++)
                    outMask[best[i].y, best[i].x] = true;
            }
            return outMask;
        }

        /// <summary>
        /// Extracts synchronized 3-direction anatomical torso (+ optional lower-leg) silhouettes,
        /// stripping baked appendages (tails, wings, slime puddles) to match offline extractor quality.
        /// </summary>
        public static BodyTypeSilhouette ExtractBranchSilhouettes(
            byte[,] southAlpha,
            byte[,] eastAlpha,
            byte[,] northAlpha,
            string raceDefName = "")
        {
            if (southAlpha == null || eastAlpha == null || northAlpha == null)
                return null;

            var masks = new Dictionary<string, bool[,]>
            {
                ["south"] = KeepLargestComponent(southAlpha, 24),
                ["east"] = KeepLargestComponent(eastAlpha, 24),
                ["north"] = KeepLargestComponent(northAlpha, 24)
            };

            foreach (var kv in masks)
            {
                int h = kv.Value.GetLength(0);
                int w = kv.Value.GetLength(1);
                if (h < 32 || w < 32 || CountTrue(kv.Value) < 64)
                    return null;
            }

            bool[,] ms = masks["south"];
            int hs = ms.GetLength(0);
            int ws = ms.GetLength(1);
            GetYBounds(ms, out int ytRaw, out int ybRaw);
            int rawSpan = ybRaw - ytRaw;
            if (rawSpan < 12)
                return null;

            bool isHuman = string.Equals(raceDefName, "Human", StringComparison.OrdinalIgnoreCase);

            // Step 1a: Estimate upper-torso centerline from [10%..36%] of rawSpan so asymmetric
            // baked side tails/props can be trimmed BEFORE detecting leg gaps, slime puddles, and hip yBot!
            var rawX0 = new int[hs];
            var rawX1 = new int[hs];
            var rawValid = new bool[hs];
            for (int y = ytRaw; y <= ybRaw; y++)
            {
                if (GetRowXBounds(ms, y, out int rx0, out int rx1) >= 2)
                {
                    rawX0[y] = rx0;
                    rawX1[y] = rx1;
                    rawValid[y] = true;
                }
            }

            int uc0 = ClampIdx(ytRaw + (int)(0.10 * rawSpan), 0, hs - 1);
            int uc1 = ClampIdx(ytRaw + (int)(0.36 * rawSpan), uc0, hs - 1);
            var upperCenters = new List<double>(Math.Max(4, uc1 - uc0 + 1));
            for (int y = uc0; y <= uc1; y++)
            {
                if (rawValid[y])
                    upperCenters.Add((rawX0[y] + rawX1[y]) * 0.5 / ws);
            }
            double upperCxNorm = 0.5;
            if (upperCenters.Count > 0)
            {
                upperCenters.Sort();
                upperCxNorm = upperCenters[upperCenters.Count / 2];
            }

            var hwRow = new double[hs];
            var symMinSideHwRow = new double[hs];
            var cxRow = new double[hs];
            Array.Fill(cxRow, upperCxNorm);
            int legGaps = 0;

            for (int y = ytRaw; y <= ybRaw; y++)
            {
                if (!rawValid[y]) continue;

                double x0N = (double)rawX0[y] / ws;
                double x1N = (double)rawX1[y] / ws;
                double dl = Math.Max(0.0, upperCxNorm - x0N);
                double dr = Math.Max(0.0, x1N - upperCxNorm);
                symMinSideHwRow[y] = Math.Min(dl, dr);

                // Strip asymmetric one-sided baked tails/wings before computing vertical anatomy landmarks
                if (!isHuman)
                {
                    if (dl > dr * 1.35 + 0.015)
                        x0N = upperCxNorm - (dr * 1.15 + 0.010);
                    else if (dr > dl * 1.35 + 0.015)
                        x1N = upperCxNorm + (dl * 1.15 + 0.010);
                }

                cxRow[y] = 0.5 * (x0N + x1N);
                hwRow[y] = Math.Max(1.0 / ws, 0.5 * (x1N - x0N));

                if ((y - ytRaw) >= 0.46 * rawSpan && (y - ytRaw) <= 0.96 * rawSpan && (x1N - x0N) >= 0.10)
                {
                    int mx = Math.Clamp((int)Math.Round(cxRow[y] * ws), 0, ws - 1);
                    bool anyMid = false;
                    int m0 = Math.Max(0, mx - 1);
                    int m1 = Math.Min(ws - 1, mx + 1);
                    for (int x = m0; x <= m1; x++)
                    {
                        if (ms[y, x]) { anyMid = true; break; }
                    }
                    if (!anyMid) legGaps++;
                }
            }

            int cs0 = ClampIdx(ytRaw + (int)(0.12 * rawSpan), 0, hs - 1);
            int cs1 = ClampIdx(ytRaw + (int)(0.45 * rawSpan), cs0, hs - 1);
            double chestHw = PercentileSlice(hwRow, cs0, cs1, 75.0, 0.10);

            int ytPx = ytRaw;
            int maxTrim = Math.Min(ybRaw - 4, ytRaw + (int)(0.10 * rawSpan));
            while (ytPx < maxTrim && hwRow[ytPx] < 0.28 * chestHw)
                ytPx++;

            int remSpan = ybRaw - ytPx;
            double maxSymLowHw = chestHw;
            if (remSpan > 10)
            {
                int ls0 = ClampIdx(ytPx + (int)(0.55 * remSpan), 0, hs - 1);
                maxSymLowHw = MaxSlice(symMinSideHwRow, ls0, ybRaw);
            }

            // A slime puddle flares bilaterally on BOTH sides (symMinSideHwRow > 1.75 * chestHw),
            // whereas a baked side tail protrudes only on one side and has normal symMinSideHwRow.
            bool isSlime = string.Equals(raceDefName, "Mincho_ThingDef", StringComparison.OrdinalIgnoreCase)
                           || (maxSymLowHw > 1.75 * chestHw && !isHuman);

            bool isBean;
            if (KnownLeglessBeanRaces.Contains(raceDefName ?? ""))
            {
                isBean = true;
            }
            else if (isSlime)
            {
                isBean = false;
            }
            else
            {
                double[] hwSmChk = BoxSmooth5(hwRow);
                int s0Chk = ClampIdx(ytPx + (int)(0.40 * remSpan), 0, hs - 1);
                int s1Chk = ClampIdx(ytPx + (int)(0.84 * remSpan), s0Chk, hs - 1);
                int yHipChk = ArgMaxSlice(hwSmChk, s0Chk, s1Chk);
                double hipFracChk = (yHipChk - ytPx) / Math.Max(1.0, remSpan);
                double hipHwChk = Math.Max(0.04, hwSmChk[yHipChk]);
                int m84 = ClampIdx(ytPx + (int)(0.84 * remSpan), 0, hs - 1);
                int m92 = ClampIdx(ytPx + (int)(0.92 * remSpan), m84, hs - 1);
                double hw88Chk = MedianSlice(hwRow, m84, m92);
                isBean = legGaps < 3 && hipFracChk >= 0.645 && hw88Chk >= 0.75 * hipHwChk;
            }

            int ybPx;
            if (isSlime)
            {
                int ns0 = ClampIdx(ytRaw + (int)(0.04 * rawSpan), 0, hs - 1);
                int ns1 = ClampIdx(ytRaw + (int)(0.18 * rawSpan), ns0, hs - 1);
                if (ns1 - ns0 >= 2)
                    ytPx = ArgMinSlice(hwRow, ns0, ns1);
                ybPx = Math.Min(ybRaw, ytPx + Math.Max(20, (int)Math.Round(3.15 * chestHw * ws)));
            }
            else if (isBean)
            {
                ybPx = ybRaw;
            }
            else
            {
                double[] hwSm = BoxSmooth5(hwRow);
                int c0 = ClampIdx(ytPx + (int)(0.16 * remSpan), 0, hs - 1);
                int c1 = ClampIdx(ytPx + (int)(0.44 * remSpan), c0, hs - 1);
                int yChest = c1 > c0 ? ArgMaxSlice(hwSm, c0, c1) : ytPx + (int)(0.28 * remSpan);

                int w0 = ClampIdx(Math.Max(yChest + 1, ytPx + (int)(0.34 * remSpan)), 0, hs - 1);
                int w1 = ClampIdx(ytPx + (int)(0.56 * remSpan), 0, hs - 1);
                int yWaist = w1 > w0 + 2 ? ArgMinSlice(hwSm, w0, w1) : ytPx + (int)(0.46 * remSpan);

                int s0 = Math.Max(yWaist + 2, ytPx + (int)(0.48 * remSpan));
                int s1 = ytPx + (int)(0.74 * remSpan);
                if (s1 <= s0)
                {
                    s0 = ytPx + (int)(0.46 * remSpan);
                    s1 = ytPx + (int)(0.74 * remSpan);
                }
                s0 = ClampIdx(s0, 0, hs - 1);
                s1 = ClampIdx(s1, s0, hs - 1);
                int yHip = ArgMaxSlice(hwSm, s0, s1);
                int torsoSpan = (int)Math.Round((yHip - ytPx) / 0.77);

                int t0 = Math.Min(ybRaw - 1, yHip + Math.Max(2, (int)(0.05 * remSpan)));
                int t1 = Math.Min(ybRaw, ytPx + (int)(0.78 * remSpan));
                if (t1 > t0 + 2)
                {
                    int yPinch = ArgMinSlice(hwSm, t0, t1);
                    if (hwSm[yPinch] < 0.82 * hwSm[yHip])
                        torsoSpan = Math.Min(torsoSpan, yPinch - ytPx);
                }
                torsoSpan = Math.Clamp(torsoSpan, (int)(0.58 * remSpan), (int)(0.84 * remSpan));
                ybPx = Math.Min(ybRaw, ytPx + torsoSpan);
            }

            double ytNorm = (double)ytPx / hs;
            double ybNorm = (double)ybPx / hs;

            var southHwRef = new double[SampleCount];
            Array.Fill(southHwRef, chestHw);
            double[] southLegHwRef = null;
            double southCxMed = upperCxNorm;

            var dirResults = new Dictionary<string, DirSilhouette>(3);
            foreach (string d in new[] { "south", "east", "north" })
            {
                bool[,] md = masks[d];
                int hd = md.GetLength(0);
                int wd = md.GetLength(1);
                GetYBounds(md, out int ydMin, out int ydMax);
                double rawDTop = (double)ydMin / hd;
                double dYTop = d != "south" ? Math.Max(ytNorm, Math.Min(ytNorm + 0.018, rawDTop)) : ytNorm;
                double dYBot = ybNorm;

                double y0Px = dYTop * hd;
                double y1Px = dYBot * hd;
                double spanPx = Math.Max(8.0, y1Px - y0Px);
                int band = Math.Max(1, (int)Math.Round(spanPx * 0.025));

                var xminA = new double[SampleCount];
                var xmaxA = new double[SampleCount];
                var valid = new bool[SampleCount];
                int validCount = 0;

                for (int i = 0; i < SampleCount; i++)
                {
                    double frac = (double)i / (SampleCount - 1);
                    int yc = (int)Math.Round(y0Px + frac * spanPx);
                    int r0 = Math.Max(0, yc - band);
                    int r1 = Math.Min(hd - 1, yc + band);
                    if (GetBandXBounds(md, r0, r1, out int bx0, out int bx1) >= 2)
                    {
                        xminA[i] = (double)bx0 / wd;
                        xmaxA[i] = (double)bx1 / wd;
                        valid[i] = true;
                        validCount++;
                    }
                }

                if (validCount < 5)
                    return null;

                InterpolateMissing(xminA, valid);
                InterpolateMissing(xmaxA, valid);

                var cxA = new double[SampleCount];
                var hwA = new double[SampleCount];

                if (d == "south")
                {
                    var cxRaw = new double[SampleCount];
                    for (int i = 0; i < SampleCount; i++) cxRaw[i] = 0.5 * (xminA[i] + xmaxA[i]);
                    southCxMed = MedianSlice(cxRaw, 2, 8);

                    if (!isSlime && !isHuman)
                    {
                        for (int i = 0; i < SampleCount; i++)
                        {
                            double dl = Math.Max(0.0, southCxMed - xminA[i]);
                            double dr = Math.Max(0.0, xmaxA[i] - southCxMed);
                            if (dl > dr * 1.35 + 0.015)
                                xminA[i] = southCxMed - (dr * 1.15 + 0.010);
                            else if (dr > dl * 1.35 + 0.015)
                                xmaxA[i] = southCxMed + (dl * 1.15 + 0.010);
                        }
                    }
                    for (int i = 0; i < SampleCount; i++)
                    {
                        cxA[i] = 0.5 * (xminA[i] + xmaxA[i]);
                        hwA[i] = Math.Max(1.0 / wd, 0.5 * (xmaxA[i] - xminA[i]));
                    }
                    if (isSlime)
                    {
                        double cxMed = MedianSlice(cxA, 2, 10);
                        for (int i = 0; i < SampleCount; i++)
                        {
                            if (hwA[i] > chestHw * 1.10)
                            {
                                hwA[i] = chestHw * 1.08;
                                cxA[i] = cxMed;
                            }
                        }
                    }
                    else if (!isBean)
                    {
                        double hipHw = MaxSlice(hwA, 14, 19);
                        for (int i = 19; i < SampleCount; i++)
                        {
                            double tP = (double)(i - 18) / (SampleCount - 1 - 18);
                            double minPHw = hipHw * (1.0 - 0.24 * tP);
                            hwA[i] = Math.Max(minPHw, Math.Min(hipHw * 1.04, hwA[i]));
                        }
                    }
                    Array.Copy(hwA, southHwRef, SampleCount);
                }
                else if (d == "east")
                {
                    double upXmin = MedianSlice(xminA, 3, 10);
                    double upXmax = MedianSlice(xmaxA, 3, 10);
                    if (isSlime)
                    {
                        for (int i = 11; i < SampleCount; i++)
                        {
                            xmaxA[i] = Math.Min(xmaxA[i], upXmax + 0.020);
                            xminA[i] = Math.Max(xminA[i], upXmin - 0.015);
                        }
                    }
                    else if (!isHuman)
                    {
                        double spineRef = PercentileSlice(xminA, 2, 10, 50.0, upXmin);
                        for (int i = 0; i < SampleCount; i++)
                        {
                            double minAllowedBack = spineRef - Math.Max(0.055, southHwRef[i] * 0.45);
                            if (xminA[i] < minAllowedBack)
                                xminA[i] = minAllowedBack;
                        }
                    }
                    for (int i = 0; i < SampleCount; i++)
                    {
                        cxA[i] = 0.5 * (xminA[i] + xmaxA[i]);
                        hwA[i] = Math.Max(1.0 / wd, 0.5 * (xmaxA[i] - xminA[i]));
                    }
                }
                else
                {
                    var midTmp = new double[SampleCount];
                    for (int i = 0; i < SampleCount; i++) midTmp[i] = 0.5 * (xminA[i] + xmaxA[i]);
                    double upCx = MedianSlice(midTmp, 3, 10);
                    for (int i = 0; i < SampleCount; i++)
                    {
                        double lim = southHwRef[i] * 1.06;
                        xminA[i] = Math.Max(xminA[i], upCx - lim);
                        xmaxA[i] = Math.Min(xmaxA[i], upCx + lim);
                        cxA[i] = 0.5 * (xminA[i] + xmaxA[i]);
                        hwA[i] = Math.Max(1.0 / wd, 0.5 * (xmaxA[i] - xminA[i]));
                    }
                    if (!isSlime)
                    {
                        for (int i = 4; i <= 16; i++)
                            hwA[i] = Math.Max(hwA[i], southHwRef[i] * 0.98);
                    }
                }

                if (isBean && d != "south")
                {
                    double refLoHw = MedianSlice(hwA, 14, 19);
                    double minTipHw = Math.Max(0.035, refLoHw * 0.68);
                    for (int i = 19; i < SampleCount; i++)
                        if (hwA[i] < minTipHw) hwA[i] = minTipHw;
                }

                var cxS = (double[])cxA.Clone();
                var hwS = (double[])hwA.Clone();
                for (int i = 1; i < SampleCount - 1; i++)
                {
                    cxS[i] = 0.25 * cxA[i - 1] + 0.5 * cxA[i] + 0.25 * cxA[i + 1];
                    hwS[i] = Math.Max(hwA[i] * 0.985, 0.25 * hwA[i - 1] + 0.5 * hwA[i] + 0.25 * hwA[i + 1]);
                }

                var dirSil = new DirSilhouette
                {
                    YTop = Round4(dYTop),
                    YBot = Round4(dYBot),
                    Cx = ToFloatArray4(cxS),
                    Hw = ToFloatArray4(hwS)
                };

                if (!isBean && !isSlime)
                {
                    double dYFoot = (double)ydMax / hd;
                    if (dYFoot > dYBot + 0.04)
                    {
                        double ly0 = dYBot * hd;
                        double ly1 = dYFoot * hd;
                        double lspan = Math.Max(4.0, ly1 - ly0);
                        int lband = Math.Max(1, (int)Math.Round(lspan * 0.04));

                        var lxmin = new double[LegSampleCount];
                        var lxmax = new double[LegSampleCount];
                        var lvalid = new bool[LegSampleCount];
                        int lvCount = 0;

                        for (int li = 0; li < LegSampleCount; li++)
                        {
                            double lf = (double)li / (LegSampleCount - 1);
                            int lyc = (int)Math.Round(ly0 + lf * lspan);
                            int r0 = Math.Max(0, lyc - lband);
                            int r1 = Math.Min(hd - 1, lyc + lband);
                            if (GetBandXBounds(md, r0, r1, out int bx0, out int bx1) >= 2)
                            {
                                lxmin[li] = (double)bx0 / wd;
                                lxmax[li] = (double)bx1 / wd;
                                lvalid[li] = true;
                                lvCount++;
                            }
                        }

                        if (lvCount >= 3)
                        {
                            InterpolateMissing(lxmin, lvalid);
                            InterpolateMissing(lxmax, lvalid);

                            if (d == "south" && !isHuman)
                            {
                                for (int li = 0; li < LegSampleCount; li++)
                                {
                                    double dl = Math.Max(0.0, southCxMed - lxmin[li]);
                                    double dr = Math.Max(0.0, lxmax[li] - southCxMed);
                                    if (dl > dr * 1.35 + 0.015)
                                        lxmin[li] = southCxMed - (dr * 1.15 + 0.010);
                                    else if (dr > dl * 1.35 + 0.015)
                                        lxmax[li] = southCxMed + (dl * 1.15 + 0.010);
                                }
                            }
                            else if (d == "east")
                            {
                                double torsoBotHw = Math.Max(0.04, hwS[SampleCount - 1]);
                                for (int li = 0; li < LegSampleCount; li++)
                                {
                                    double legRefVal = southLegHwRef != null ? southLegHwRef[li] : southHwRef[SampleCount - 1];
                                    double maxLegDepth = Math.Min(2.0 * legRefVal * 0.98, 2.0 * torsoBotHw * 1.18);
                                    if (lxmax[li] - lxmin[li] > maxLegDepth)
                                        lxmin[li] = lxmax[li] - maxLegDepth;
                                }
                            }
                            else if (d == "north")
                            {
                                double legUpCx = MedianSlice(cxS, 4, 11);
                                for (int li = 0; li < LegSampleCount; li++)
                                {
                                    double legRefVal = southLegHwRef != null ? southLegHwRef[li] : southHwRef[SampleCount - 1];
                                    double lim = legRefVal * 1.06;
                                    lxmin[li] = Math.Max(lxmin[li], legUpCx - lim);
                                    lxmax[li] = Math.Min(lxmax[li], legUpCx + lim);
                                }
                            }

                            var lcx = new double[LegSampleCount];
                            var lhw = new double[LegSampleCount];
                            for (int li = 0; li < LegSampleCount; li++)
                            {
                                lcx[li] = 0.5 * (lxmin[li] + lxmax[li]);
                                lhw[li] = Math.Max(0.015, 0.5 * (lxmax[li] - lxmin[li]));
                            }
                            lcx[0] = cxS[SampleCount - 1];
                            lhw[0] = hwS[SampleCount - 1];

                            var lcxS = (double[])lcx.Clone();
                            var lhwS = (double[])lhw.Clone();
                            for (int li = 1; li < LegSampleCount - 1; li++)
                            {
                                lcxS[li] = 0.25 * lcx[li - 1] + 0.5 * lcx[li] + 0.25 * lcx[li + 1];
                                lhwS[li] = 0.25 * lhw[li - 1] + 0.5 * lhw[li] + 0.25 * lhw[li + 1];
                            }

                            if (d == "south")
                                southLegHwRef = lhwS;

                            dirSil.YFoot = Round4(dYFoot);
                            dirSil.LegCx = ToFloatArray4(lcxS);
                            dirSil.LegHw = ToFloatArray4(lhwS);
                        }
                    }
                }

                dirResults[d] = dirSil;
            }

            var result = new BodyTypeSilhouette
            {
                South = dirResults["south"],
                East = dirResults["east"],
                North = dirResults["north"]
            };
            result.ComputeWaistAnchor();
            return result;
        }

        public static bool HasSemanticNonTorsoName(string defName, string wornGraphicPath)
        {
            string combined = $"{defName} {wornGraphicPath}".ToLowerInvariant();
            for (int i = 0; i < NonTorsoSubstrings.Length; i++)
            {
                if (combined.Contains(NonTorsoSubstrings[i]))
                    return true;
            }

            foreach (string tok in TokenizeIdentifier(defName))
                if (NonTorsoTokens.Contains(tok)) return true;

            string fileName = string.IsNullOrEmpty(wornGraphicPath) ? "" : Path.GetFileName(wornGraphicPath);
            foreach (string tok in TokenizeIdentifier(fileName))
                if (NonTorsoTokens.Contains(tok)) return true;

            return false;
        }

        public static bool IsNonTorsoByGeometry(byte[,] southAlpha, byte[,] eastAlpha, BodyTypeSilhouette ownerSil)
        {
            if (southAlpha == null || eastAlpha == null || ownerSil?.South == null)
                return false;

            int sh = southAlpha.GetLength(0), sw = southAlpha.GetLength(1);
            int eh = eastAlpha.GetLength(0), ew = eastAlpha.GetLength(1);

            int sCount = 0, syMin = sh, syMax = -1;
            for (int y = 0; y < sh; y++)
            {
                for (int x = 0; x < sw; x++)
                {
                    if (southAlpha[y, x] > 24)
                    {
                        sCount++;
                        if (y < syMin) syMin = y;
                        if (y > syMax) syMax = y;
                    }
                }
            }

            int eCount = 0;
            for (int y = 0; y < eh; y++)
                for (int x = 0; x < ew; x++)
                    if (eastAlpha[y, x] > 24) eCount++;

            if (sCount < 24 && eCount < 24) return true;
            if (sCount < 16) return true;

            float ay0 = (float)syMin / sh;
            float ay1 = (float)syMax / sh;
            float yt = ownerSil.South.YTop;
            float yb = ownerSil.South.YBot;
            float th = Math.Max(0.10f, yb - yt);

            if (ay1 <= yt + 0.25f * th) return true;
            if (ay0 >= yt + 0.54f * th) return true;

            float cxMed = MedianFloat(ownerSil.South.Cx);
            float hwMed = Math.Max(0.05f, MedianFloat(ownerSil.South.Hw));
            int ty0 = Math.Clamp((int)Math.Round(yt * sh), 0, sh);
            int ty1 = Math.Clamp((int)Math.Round(yb * sh), ty0, sh);
            int tx0 = Math.Clamp((int)Math.Round((cxMed - hwMed * 1.05f) * sw), 0, sw);
            int tx1 = Math.Clamp((int)Math.Round((cxMed + hwMed * 1.05f) * sw), tx0, sw);
            int boxArea = Math.Max(1, (ty1 - ty0) * (tx1 - tx0));
            int hit = 0;
            for (int y = ty0; y < ty1; y++)
                for (int x = tx0; x < tx1; x++)
                    if (southAlpha[y, x] > 24) hit++;
            if ((float)hit / boxArea < 0.11f) return true;

            if (eCount >= 16 && ownerSil.East != null)
            {
                float ecxMed = MedianFloat(ownerSil.East.Cx);
                float ehwMed = Math.Max(0.04f, MedianFloat(ownerSil.East.Hw));
                int ety0 = Math.Clamp((int)Math.Round((yt + 0.16f * th) * eh), 0, eh);
                int ety1 = Math.Clamp((int)Math.Round((yt + 0.78f * th) * eh), ety0, eh);
                int etx0 = Math.Clamp((int)Math.Round((ecxMed - ehwMed * 0.75f) * ew), 0, ew);
                int etx1 = Math.Clamp((int)Math.Round((ecxMed + ehwMed * 0.90f) * ew), etx0, ew);
                int eArea = Math.Max(1, (ety1 - ety0) * (etx1 - etx0));
                int eHit = 0;
                for (int y = ety0; y < ety1; y++)
                    for (int x = etx0; x < etx1; x++)
                        if (eastAlpha[y, x] > 24) eHit++;
                if ((float)eHit / eArea < 0.09f) return true;
            }

            return false;
        }

        /// <summary>
        /// Analyzes garment category, detached footwear transparent gaps (cuts),
        /// and connected-stocking two-leg bifurcation below pelvis (PelvisEnd + HemArc for legless bean wearers).
        /// </summary>
        public static Garment AnalyzeGarment(
            string defName,
            string wornPath,
            RaceProfile ownerRace,
            Dictionary<string, (byte[,] south, byte[,] east, byte[,] north)> variants,
            string sharedUnsuffixedBodyType = null)
        {
            string combined = $"{defName}/{wornPath}";
            string kind = "shirt";
            if (CapeRegex.IsMatch(combined)) kind = "cape";
            else if (ArmorRegex.IsMatch(combined)) kind = "armor";
            else if (DressRegex.IsMatch(combined)) kind = "dress";
            else if (CoatRegex.IsMatch(combined)) kind = "coat";

            var cuts = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            bool allFlared = variants != null && variants.Count > 0;
            float bestBifurcationPelvisEnd = 1f;
            bool foundConnectedBifurcation = false;

            if (variants != null && ownerRace != null)
            {
                foreach (var kv in variants)
                {
                    string bt = kv.Key;
                    if (!ownerRace.TryGetBodyType(bt, out _, out var sil) || sil?.South == null)
                        continue;

                    var (sa, ea, na) = kv.Value;
                    if (sa == null || ea == null || na == null) continue;

                    var dirAlphas = new[] { (sa, sil.South, "south"), (ea, sil.East ?? sil.South, "east"), (na, sil.North ?? sil.South, "north") };
                    var dirCuts = new List<float>(3);

                    foreach (var (a, s, dName) in dirAlphas)
                    {
                        int h = a.GetLength(0);
                        int w = a.GetLength(1);
                        float top = s.YTop;
                        float bottom = s.YBot;

                        var rowHas = new bool[h];
                        int upperOpaqueRows = 0;
                        int lo = Math.Clamp((int)((bottom - 0.06f * (bottom - top)) * h), 0, h - 1);
                        float hiNorm = s.HasLegs ? Math.Max(bottom + 0.085f, s.YFoot) : bottom + 0.085f;
                        int hi = Math.Clamp((int)(hiNorm * h), lo + 1, h);

                        for (int y = 0; y < h; y++)
                        {
                            bool any = false;
                            for (int x = 0; x < w; x++)
                            {
                                if (a[y, x] > 8) { any = true; break; }
                            }
                            rowHas[y] = any;
                            if (y < lo && any) upperOpaqueRows++;
                        }

                        if (s.HasLegs && upperOpaqueRows > 0.18f * h)
                        {
                            int bestStart = -1, bestLen = 0, curStart = -1, curLen = 0;
                            for (int y = lo; y < hi; y++)
                            {
                                if (!rowHas[y])
                                {
                                    if (curLen == 0) curStart = y;
                                    curLen++;
                                    if (curLen > bestLen) { bestLen = curLen; bestStart = curStart; }
                                }
                                else curLen = 0;
                            }

                            if (bestLen >= Math.Max(3, (int)(0.016f * h)))
                            {
                                int cutRow = bestStart + bestLen / 2;
                                int belowRows = 0;
                                for (int y = cutRow; y < h; y++)
                                    if (rowHas[y]) belowRows++;
                                if (belowRows > 0.035f * h)
                                {
                                    dirCuts.Add((float)Math.Round((cutRow + 0.5f) / h, 5));
                                }
                            }
                        }

                        if (dName == "south")
                        {
                            float upperW = MedianBandWidth(a, top, bottom, 0.19f, 0.41f);
                            float lowerW = MedianBandWidth(a, top, bottom, 0.85f, 1.02f);
                            float maxSilHw = 0.12f;
                            for (int i = 0; i < s.Hw.Length; i++)
                                if (s.Hw[i] > maxSilHw) maxSilHw = s.Hw[i];
                            bool isFlared = lowerW > Math.Max(upperW * 1.28f, 2.42f * maxSilHw) && upperW > 0.06f;
                            if (!isFlared) allFlared = false;
                        }
                    }

                    if (dirCuts.Count == 3)
                    {
                        cuts[bt] = dirCuts.ToArray();
                    }
                    else if (sil.South.HasLegs)
                    {
                        if (TryDetectConnectedLegBifurcation(sa, na, sil.South, out float pelvisEnd))
                        {
                            if (!foundConnectedBifurcation || pelvisEnd < bestBifurcationPelvisEnd)
                            {
                                bestBifurcationPelvisEnd = pelvisEnd;
                                foundConnectedBifurcation = true;
                            }
                        }
                    }
                }
            }
            else
            {
                allFlared = false;
            }

            if (kind == "shirt" && allFlared)
                kind = "dress";

            return new Garment
            {
                Kind = kind,
                SharedSource = sharedUnsuffixedBodyType,
                Cuts = cuts.Count > 0 ? cuts : null,
                PelvisEnd = foundConnectedBifurcation && cuts.Count == 0 ? Round4(bestBifurcationPelvisEnd) : 1f,
                HemArc = foundConnectedBifurcation && cuts.Count == 0 ? 0.032f : 0f,
                IsAutoExtracted = true
            };
        }

        private static bool TryDetectConnectedLegBifurcation(
            byte[,] southAlpha,
            byte[,] northAlpha,
            DirSilhouette southSil,
            out float pelvisEnd)
        {
            pelvisEnd = 1f;
            if (!southSil.HasLegs) return false;

            bool foundS = TryFindBifurcationOnset(southAlpha, southSil.YTop, southSil.YBot, southSil.YFoot, out float onsetS);
            bool foundN = TryFindBifurcationOnset(northAlpha, southSil.YTop, southSil.YBot, southSil.YFoot, out float onsetN);
            if (!foundS && !foundN) return false;

            float onset = foundS && foundN ? Math.Min(onsetS, onsetN) : (foundS ? onsetS : onsetN);
            pelvisEnd = Math.Clamp(onset, 0.88f, 0.995f);
            return true;
        }

        private static bool TryFindBifurcationOnset(byte[,] alpha, float yTop, float yBot, float yFoot, out float pelvisEndFrac)
        {
            pelvisEndFrac = 1f;
            if (alpha == null) return false;
            int h = alpha.GetLength(0);
            int w = alpha.GetLength(1);
            float torsoH = Math.Max(0.05f, yBot - yTop);
            int yStart = Math.Clamp((int)((yTop + 0.88f * torsoH) * h), 0, h - 1);
            int yEnd = Math.Clamp((int)(Math.Min(0.98f, yFoot) * h), yStart + 1, h);
            int minRun = Math.Max(3, (int)((yEnd - yStart) * 0.22f));

            int run = 0;
            int onsetRow = -1;
            for (int y = yStart; y < yEnd; y++)
            {
                int segments = 0;
                int segLen = 0;
                for (int x = 0; x < w; x++)
                {
                    if (alpha[y, x] > 24)
                    {
                        segLen++;
                    }
                    else
                    {
                        if (segLen >= 2) segments++;
                        segLen = 0;
                    }
                }
                if (segLen >= 2) segments++;

                if (segments >= 2)
                {
                    if (run == 0) onsetRow = y;
                    run++;
                    if (run >= minRun)
                    {
                        float yNorm = (float)onsetRow / h;
                        pelvisEndFrac = (yNorm - yTop) / torsoH;
                        return true;
                    }
                }
                else
                {
                    run = 0;
                }
            }
            return false;
        }

        private static float MedianBandWidth(byte[,] alpha, float yTop, float yBot, float f0, float f1)
        {
            int h = alpha.GetLength(0);
            int w = alpha.GetLength(1);
            int r0 = Math.Clamp((int)((yTop + f0 * (yBot - yTop)) * h), 0, h);
            int r1 = Math.Clamp((int)((yTop + f1 * (yBot - yTop)) * h), r0, h);
            if (r1 <= r0) return 0f;

            var widths = new List<double>(r1 - r0);
            for (int y = r0; y < r1; y++)
            {
                int x0 = -1, x1 = -1;
                for (int x = 0; x < w; x++)
                {
                    if (alpha[y, x] > 40)
                    {
                        if (x0 < 0) x0 = x;
                        x1 = x;
                    }
                }
                widths.Add(x0 >= 0 ? (double)(x1 - x0 + 1) / w : 0.0);
            }
            if (widths.Count == 0) return 0f;
            widths.Sort();
            return (float)widths[widths.Count / 2];
        }

        private static IEnumerable<string> TokenizeIdentifier(string text)
        {
            if (string.IsNullOrEmpty(text)) yield break;
            string spaced = CamelBoundaryRegex.Replace(text, "$1 $2");
            foreach (string tok in NonAlnumSplitRegex.Split(spaced))
            {
                if (!string.IsNullOrEmpty(tok))
                    yield return tok;
            }
        }

        private static int CountTrue(bool[,] mask)
        {
            int c = 0, h = mask.GetLength(0), w = mask.GetLength(1);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (mask[y, x]) c++;
            return c;
        }

        private static void GetYBounds(bool[,] mask, out int yMin, out int yMax)
        {
            int h = mask.GetLength(0), w = mask.GetLength(1);
            yMin = h;
            yMax = -1;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (mask[y, x])
                    {
                        if (y < yMin) yMin = y;
                        if (y > yMax) yMax = y;
                        break;
                    }
                }
            }
            if (yMax < yMin) { yMin = 0; yMax = 0; }
        }

        private static int GetRowXBounds(bool[,] mask, int y, out int xMin, out int xMax)
        {
            int w = mask.GetLength(1);
            xMin = -1; xMax = -1;
            int count = 0;
            for (int x = 0; x < w; x++)
            {
                if (mask[y, x])
                {
                    if (xMin < 0) xMin = x;
                    xMax = x;
                    count++;
                }
            }
            return count;
        }

        private static int GetBandXBounds(bool[,] mask, int r0, int r1, out int xMin, out int xMax)
        {
            int w = mask.GetLength(1);
            xMin = -1; xMax = -1;
            int cols = 0;
            for (int x = 0; x < w; x++)
            {
                bool colAny = false;
                for (int y = r0; y <= r1; y++)
                {
                    if (mask[y, x]) { colAny = true; break; }
                }
                if (colAny)
                {
                    if (xMin < 0) xMin = x;
                    xMax = x;
                    cols++;
                }
            }
            return cols;
        }

        private static void InterpolateMissing(double[] arr, bool[] valid)
        {
            int n = arr.Length;
            int first = -1, last = -1;
            for (int i = 0; i < n; i++)
            {
                if (valid[i])
                {
                    if (first < 0) first = i;
                    last = i;
                }
            }
            if (first < 0) return;
            for (int i = 0; i < first; i++) arr[i] = arr[first];
            for (int i = last + 1; i < n; i++) arr[i] = arr[last];

            int prev = first;
            for (int i = first + 1; i <= last; i++)
            {
                if (valid[i])
                {
                    if (i > prev + 1)
                    {
                        for (int k = prev + 1; k < i; k++)
                        {
                            double t = (double)(k - prev) / (i - prev);
                            arr[k] = arr[prev] * (1.0 - t) + arr[i] * t;
                        }
                    }
                    prev = i;
                }
            }
        }

        private static double[] BoxSmooth5(double[] src)
        {
            int n = src.Length;
            var dst = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sum = 0.0;
                for (int k = -2; k <= 2; k++)
                {
                    int idx = i + k;
                    if (idx >= 0 && idx < n) sum += src[idx];
                }
                dst[i] = sum / 5.0;
            }
            return dst;
        }

        private static int ClampIdx(int val, int lo, int hi) => Math.Clamp(val, lo, Math.Max(lo, hi));

        private static int ArgMaxSlice(double[] arr, int i0, int i1)
        {
            int best = i0;
            for (int i = i0 + 1; i <= i1 && i < arr.Length; i++)
                if (arr[i] > arr[best]) best = i;
            return best;
        }

        private static int ArgMinSlice(double[] arr, int i0, int i1)
        {
            int best = i0;
            for (int i = i0 + 1; i <= i1 && i < arr.Length; i++)
                if (arr[i] < arr[best]) best = i;
            return best;
        }

        private static double MaxSlice(double[] arr, int i0, int i1)
        {
            double m = arr[i0];
            for (int i = i0 + 1; i <= i1 && i < arr.Length; i++)
                if (arr[i] > m) m = arr[i];
            return m;
        }

        private static double MedianSlice(double[] arr, int i0, int i1)
        {
            return PercentileSlice(arr, i0, i1, 50.0, 0.0);
        }

        private static float MedianFloat(float[] arr)
        {
            if (arr == null || arr.Length == 0) return 0.5f;
            var tmp = (float[])arr.Clone();
            Array.Sort(tmp);
            int mid = tmp.Length / 2;
            return (tmp.Length & 1) == 1 ? tmp[mid] : 0.5f * (tmp[mid - 1] + tmp[mid]);
        }

        private static double PercentileSlice(double[] arr, int i0, int i1, double pct, double fallback)
        {
            if (arr == null || arr.Length == 0 || i1 < i0) return fallback;
            i0 = Math.Clamp(i0, 0, arr.Length - 1);
            i1 = Math.Clamp(i1, i0, arr.Length - 1);
            int len = i1 - i0 + 1;
            var sub = new double[len];
            Array.Copy(arr, i0, sub, 0, len);
            Array.Sort(sub);
            if (len == 1) return sub[0];
            double pos = Math.Clamp(pct / 100.0, 0.0, 1.0) * (len - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(len - 1, lo + 1);
            double frac = pos - lo;
            return sub[lo] * (1.0 - frac) + sub[hi] * frac;
        }

        private static float Round4(double v) => (float)Math.Round(v, 4);

        private static float[] ToFloatArray4(double[] src)
        {
            var res = new float[src.Length];
            for (int i = 0; i < src.Length; i++)
                res[i] = (float)Math.Round(src[i], 4);
            return res;
        }
    }
}
