using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Networking;

namespace F15PIPeregrineMod
{
    public enum WsoMood
    {
        Calm,
        Tense,
        Panicked,
        Wounded
    }

    public enum WsoPriority
    {
        Ambient,
        Normal,
        High,
        Critical
    }

    /// <summary>
    /// F-4 Phantom WSO voice-library architecture adapted for the F-15PI Peregrine ("Jester" WSO).
    /// Supports built-in embedded WAV resources inside F15PIPeregrineMod.dll plus optional disk overrides.
    /// </summary>
    public static class F15PIWsoVoiceLibrary
    {
        internal sealed class VoiceClipData
        {
            public string FilePath;
            public string FileName;
            public WsoMood Mood;
            public string Tag;
            public int SampleRate;
            public float[] Samples;
        }

        private static readonly string[] KnownEventTags = new string[]
        {
            "evade_break_right", "evade_break_left", "sys_avionics_out", "sys_engine_fire", "sys_canopy_gone",
            "wounded_breathe", "bda_winchester", "contact_bandit", "flow_touchdown", "flow_gear_down",
            "flow_scope_hot", "target_locked", "missile_launch", "sys_comp_stall", "shack_ground",
            "aircraft_hit", "evade_defend", "flow_gear_up", "flow_startup", "threat_clear",
            "multi_launch", "wounded_pain", "contact_sam", "evade_chaff", "evade_flare",
            "six_warning", "warn_pull_up", "warn_over_g", "warn_bingo", "warn_eject",
            "bingo_fuel", "jeff_jam", "bda_splash", "splash_air", "sam_launch",
            "wpn_magnum", "wpn_pickle", "rwr_spike", "wheels_up", "gear_down",
            "hit_react", "wpn_rifle", "alt_close", "alt_level", "bda_miss",
            "wpn_fox3", "wpn_fox1", "wpn_fox2", "wpn_guns", "flow_rtb",
            "alt_high", "pull_up", "bda_hit", "alt_low", "magnum",
            "pickle", "rifle", "spike", "fox3", "fox2",
            "fox1", "guns", "ack",
            "clock_01", "clock_02", "clock_03", "clock_04", "clock_05", "clock_06",
            "clock_07", "clock_08", "clock_09", "clock_10", "clock_11", "clock_12"
        };

        private static readonly Dictionary<string, string> TagAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "rwr_spike",    "spike" },
            { "target_locked","ack" },
            { "fox3",         "wpn_fox3" },
            { "fox2",         "wpn_fox2" },
            { "fox1",         "wpn_fox1" },
            { "rifle",        "wpn_rifle" },
            { "pickle",       "wpn_pickle" },
            { "magnum",       "wpn_magnum" },
            { "guns",         "wpn_guns" },
            { "splash_air",   "bda_splash" },
            { "shack_ground", "bda_hit" },
            { "aircraft_hit", "hit_react" },
            { "wheels_up",    "flow_gear_up" },
            { "gear_down",    "flow_gear_down" },
            { "pull_up",      "warn_pull_up" },
            { "bingo_fuel",   "warn_bingo" }
        };

        private static readonly Dictionary<WsoMood, WsoMood[]> MoodFallbackOrder = new Dictionary<WsoMood, WsoMood[]>
        {
            { WsoMood.Calm,     new[] { WsoMood.Calm, WsoMood.Tense, WsoMood.Panicked, WsoMood.Wounded } },
            { WsoMood.Tense,    new[] { WsoMood.Tense, WsoMood.Calm, WsoMood.Panicked, WsoMood.Wounded } },
            { WsoMood.Panicked, new[] { WsoMood.Panicked, WsoMood.Tense, WsoMood.Calm, WsoMood.Wounded } },
            { WsoMood.Wounded,  new[] { WsoMood.Wounded, WsoMood.Panicked, WsoMood.Tense, WsoMood.Calm } }
        };

        private static readonly Dictionary<string, string[]> SecondaryTagFallbacks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "sam_launch",      new[] { "missile_launch", "spike", "contact_sam" } },
            { "missile_launch",  new[] { "spike" } },
            { "multi_launch",    new[] { "missile_launch", "spike" } },
            { "six_warning",     new[] { "contact_bandit" } },
            { "wounded_pain",    new[] { "hit_react" } },
            { "sys_canopy_gone", new[] { "hit_react" } },
            { "wpn_fox3",        new[] { "wpn_fox1" } },
            { "jeff_jam",        new[] { "ack" } }
        };

        private static readonly Dictionary<string, string> SubtitleLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "flow_startup",      "Backseat's hot, checklist complete" },
            { "flow_gear_up",      "Gear's coming up, clean!" },
            { "flow_gear_down",    "Three green, gear down and locked!" },
            { "flow_scope_hot",    "Scope's hot, scanning" },
            { "flow_rtb",          "Pointing it home, RTB" },
            { "flow_touchdown",    "We're down. Welcome back." },
            { "ack",               "Target locked, cleared hot!" },
            { "spike",             "Spike on RWR!" },
            { "missile_launch",    "Missile launch!" },
            { "sam_launch",        "SAM launch!" },
            { "multi_launch",      "Multiple launches! Defend!" },
            { "evade_break_left",  "Break left!" },
            { "evade_break_right", "Break right!" },
            { "evade_defend",      "Defend! Beam it!" },
            { "evade_flare",       "Flares!" },
            { "evade_chaff",       "Chaff!" },
            { "threat_clear",      "Threat clear" },
            { "jeff_jam",          "JEFF jamming seeker!" },
            { "wpn_fox3",          "Fox Three!" },
            { "wpn_fox2",          "Fox Two!" },
            { "wpn_fox1",          "Fox One!" },
            { "wpn_magnum",        "Magnum!" },
            { "wpn_rifle",         "Rifle!" },
            { "wpn_pickle",        "Pickle, bombs away!" },
            { "wpn_guns",          "Guns, guns, guns!" },
            { "bda_splash",        "Splash one!" },
            { "bda_hit",           "Shack! Good hit!" },
            { "bda_miss",          "No joy, missed" },
            { "bda_winchester",    "Winchester" },
            { "contact_bandit",    "Bandits" },
            { "contact_sam",       "SAM threat" },
            { "six_warning",       "Check six!" },
            { "hit_react",         "We're hit!" },
            { "wounded_pain",      "Took shrapnel back here, keep flying!" },
            { "wounded_breathe",   "Still with you, Mav..." },
            { "sys_engine_fire",   "Engine fire!" },
            { "sys_comp_stall",    "Compressor stall!" },
            { "sys_avionics_out",  "Radar's out! Scope's dead!" },
            { "sys_canopy_gone",   "Canopy's gone!" },
            { "warn_pull_up",      "Pull up!" },
            { "warn_over_g",       "Watch your G's / airspeed!" },
            { "warn_bingo",        "Bingo fuel" },
            { "warn_eject",        "EJECT! Punch out!" },
            { "alt_high",          "high" },
            { "alt_low",           "low" },
            { "alt_level",         "co-altitude" },
            { "alt_close",         "close" },
            { "clock_01",          "1 o'clock" },
            { "clock_02",          "2 o'clock" },
            { "clock_03",          "3 o'clock" },
            { "clock_04",          "4 o'clock" },
            { "clock_05",          "5 o'clock" },
            { "clock_06",          "6 o'clock" },
            { "clock_07",          "7 o'clock" },
            { "clock_08",          "8 o'clock" },
            { "clock_09",          "9 o'clock" },
            { "clock_10",          "10 o'clock" },
            { "clock_11",          "11 o'clock" },
            { "clock_12",          "12 o'clock" }
        };

        private static readonly string[] SortedKnownTags = KnownEventTags.OrderByDescending(t => t.Length).ToArray();
        private static readonly Dictionary<WsoMood, Dictionary<string, List<VoiceClipData>>> Clips = new Dictionary<WsoMood, Dictionary<string, List<VoiceClipData>>>();
        private static readonly Dictionary<string, int> LastVariantByBucket = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<int, (float[] pttIn, float[] pttOut)> RadioNoiseCache = new Dictionary<int, (float[], float[])>();

        private static bool loaded;
        private static int totalClipCount;

        public static int TotalClipCount => totalClipCount;
        public static bool HasAnyClips => totalClipCount > 0;

        public static void EnsureLoaded()
        {
            if (!loaded)
                Reload();
        }

        public static void Reload()
        {
            Clips.Clear();
            foreach (WsoMood value in Enum.GetValues(typeof(WsoMood)))
                Clips[value] = new Dictionary<string, List<VoiceClipData>>(StringComparer.OrdinalIgnoreCase);

            LastVariantByBucket.Clear();
            totalClipCount = 0;

            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int skippedUnmatched = 0;
            var sources = new List<string>();
            bool hasExplicitFolder = !string.IsNullOrEmpty(Plugin.WsoVoiceFolder?.Value?.Trim());

            foreach (string candidateRoot in GetCandidateRoots())
            {
                if (string.IsNullOrEmpty(candidateRoot) || !Directory.Exists(candidateRoot))
                    continue;

                int loadedFromRoot = 0;
                foreach (string dirPath in Directory.GetDirectories(candidateRoot))
                {
                    if (!TryParseMoodFolder(Path.GetFileName(dirPath), out WsoMood mood))
                        continue;

                    string[] files = Directory.GetFiles(dirPath)
                        .Where(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .ToArray();

                    foreach (string filePath in files)
                    {
                        if (TryPrepareTargetSlot(Path.GetFileName(filePath), mood, seenFiles, ref skippedUnmatched, out string tag)
                            && TryLoadAudioFile(filePath, mood, tag, out VoiceClipData clipData))
                        {
                            RegisterClip(clipData);
                            loadedFromRoot++;
                        }
                    }
                }

                if (loadedFromRoot > 0)
                    sources.Add($"{candidateRoot} ({loadedFromRoot})");
            }

            if (!hasExplicitFolder || totalClipCount == 0)
            {
                int embeddedCount = LoadEmbeddedVoiceResources(seenFiles, ref skippedUnmatched);
                if (embeddedCount > 0)
                    sources.Add($"built-in DLL ({embeddedCount})");
            }

            loaded = true;
            string sourceSummary = sources.Count > 0 ? string.Join(", ", sources) : "none found";
            Plugin.Log?.LogInfo(
                $"[F15PI Jester WSO] Loaded {totalClipCount} voice clips " +
                $"(Calm={CountMood(WsoMood.Calm)}, Tense={CountMood(WsoMood.Tense)}, " +
                $"Panicked={CountMood(WsoMood.Panicked)}, Wounded={CountMood(WsoMood.Wounded)}; " +
                $"skippedUnrecognized={skippedUnmatched}) from [{sourceSummary}].");
        }

        private static bool TryPrepareTargetSlot(string fileName, WsoMood mood, HashSet<string> seenFiles, ref int skippedUnmatched, out string tag)
        {
            tag = null;
            if (string.IsNullOrEmpty(fileName))
                return false;

            string key = mood + "|" + fileName;
            if (!seenFiles.Add(key))
                return false;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            tag = MatchEventTag(stem);
            if (string.IsNullOrEmpty(tag))
            {
                skippedUnmatched++;
                return false;
            }
            return true;
        }

        private static void RegisterClip(VoiceClipData clipData)
        {
            if (!Clips[clipData.Mood].TryGetValue(clipData.Tag, out List<VoiceClipData> list))
            {
                list = new List<VoiceClipData>();
                Clips[clipData.Mood][clipData.Tag] = list;
            }
            list.Add(clipData);
            totalClipCount++;
        }

        private static int LoadEmbeddedVoiceResources(HashSet<string> seenFiles, ref int skippedUnmatched)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string[] names = asm.GetManifestResourceNames()
                .Where(n => n.IndexOf(".F15PI_WSO_Voices.", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            (n.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            int loadedCount = 0;
            foreach (string resName in names)
            {
                int idx = resName.IndexOf(".F15PI_WSO_Voices.", StringComparison.OrdinalIgnoreCase);
                string rel = resName.Substring(idx + ".F15PI_WSO_Voices.".Length);
                int dotIdx = rel.IndexOf('.');
                if (dotIdx <= 0)
                    continue;

                string dirName = rel.Substring(0, dotIdx);
                string fileName = rel.Substring(dotIdx + 1);
                if (!TryParseMoodFolder(dirName, out WsoMood mood) ||
                    !TryPrepareTargetSlot(fileName, mood, seenFiles, ref skippedUnmatched, out string tag))
                    continue;

                try
                {
                    using Stream stream = asm.GetManifestResourceStream(resName);
                    if (stream == null)
                        continue;

                    byte[] rawBytes;
                    using (var ms = new MemoryStream())
                    {
                        stream.CopyTo(ms);
                        rawBytes = ms.ToArray();
                    }

                    if (TryLoadAudioBytes(rawBytes, "res://" + resName, fileName, mood, tag, out VoiceClipData clipData))
                    {
                        RegisterClip(clipData);
                        loadedCount++;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[F15PI Jester WSO] Failed loading embedded voice '{resName}': {ex.Message}");
                }
            }
            return loadedCount;
        }

        public static bool HasTagInAnyMood(string tag)
        {
            if (string.IsNullOrEmpty(tag))
                return false;

            tag = NormalizeRequestedTag(tag);
            EnsureLoaded();
            foreach (var byTag in Clips.Values)
            {
                if (byTag.TryGetValue(tag, out var list) && list.Count > 0)
                    return true;
            }
            return false;
        }

        public static string GetMoodSummary()
        {
            EnsureLoaded();
            return $"Total={totalClipCount} (Calm={CountMood(WsoMood.Calm)}, Tense={CountMood(WsoMood.Tense)}, Panicked={CountMood(WsoMood.Panicked)}, Wounded={CountMood(WsoMood.Wounded)})";
        }

        internal static bool TryBuildTransmission(
            WsoMood requestedMood,
            string[] segmentTags,
            bool withRadioClicks,
            out AudioClip compositeClip,
            out string subtitle,
            out WsoMood effectiveMood)
        {
            compositeClip = null;
            subtitle = string.Empty;
            effectiveMood = requestedMood;

            EnsureLoaded();
            if (totalClipCount == 0 || segmentTags == null || segmentTags.Length == 0)
                return false;

            var segments = new List<VoiceClipData>(segmentTags.Length);
            var usedTags = new List<string>(segmentTags.Length);

            if (!TryResolveSegment(segmentTags[0], requestedMood, allowSecondaryTag: true, out VoiceClipData firstClip, out string firstTag, out WsoMood firstMood))
                return false;

            effectiveMood = firstMood;
            segments.Add(firstClip);
            usedTags.Add(firstTag);

            for (int i = 1; i < segmentTags.Length; i++)
            {
                if (!string.IsNullOrEmpty(segmentTags[i]) &&
                    TryResolveSegment(segmentTags[i], firstMood, allowSecondaryTag: false, out VoiceClipData segClip, out string segTag, out _))
                {
                    segments.Add(segClip);
                    usedTags.Add(segTag);
                }
            }

            compositeClip = StitchSegments(segments, withRadioClicks);
            if (compositeClip == null)
                return false;

            subtitle = FormatSubtitle(usedTags);
            return true;
        }

        private static int CountMood(WsoMood mood)
        {
            if (!Clips.TryGetValue(mood, out var dict))
                return 0;
            int sum = 0;
            foreach (var kvp in dict)
                sum += kvp.Value.Count;
            return sum;
        }

        private static IEnumerable<string> GetCandidateRoots()
        {
            string configured = Plugin.WsoVoiceFolder?.Value?.Trim();
            if (!string.IsNullOrEmpty(configured))
            {
                yield return configured;
                yield break;
            }

            string asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(asmDir))
                yield return Path.Combine(asmDir, "F15PI_WSO_Voices");
        }

        private static bool TryParseMoodFolder(string dirName, out WsoMood mood)
        {
            mood = WsoMood.Calm;
            if (string.IsNullOrEmpty(dirName))
                return false;

            switch (dirName.Trim().ToLowerInvariant())
            {
                case "calm":     mood = WsoMood.Calm; return true;
                case "tense":    mood = WsoMood.Tense; return true;
                case "panicked": mood = WsoMood.Panicked; return true;
                case "wounded":  mood = WsoMood.Wounded; return true;
                default:         return false;
            }
        }

        private static string MatchEventTag(string stem)
        {
            if (string.IsNullOrEmpty(stem))
                return null;

            string low = stem.Trim().ToLowerInvariant();
            foreach (string tag in SortedKnownTags)
            {
                if (low == tag || low.StartsWith(tag + "_", StringComparison.Ordinal))
                    return TagAliases.TryGetValue(tag, out string canonical) ? canonical : tag;
            }
            return null;
        }

        private static string NormalizeRequestedTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return tag;
            return TagAliases.TryGetValue(tag, out string canonical) ? canonical : tag;
        }

        private static bool TryResolveSegment(
            string requestedTag,
            WsoMood preferredMood,
            bool allowSecondaryTag,
            out VoiceClipData clip,
            out string usedTag,
            out WsoMood usedMood)
        {
            clip = null;
            requestedTag = NormalizeRequestedTag(requestedTag);
            usedTag = requestedTag;
            usedMood = preferredMood;

            if (TryPickFromMoodChain(requestedTag, preferredMood, out clip, out usedMood))
            {
                usedTag = requestedTag;
                return true;
            }

            if (allowSecondaryTag && SecondaryTagFallbacks.TryGetValue(requestedTag, out string[] fallbacks))
            {
                foreach (string fbTag in fallbacks)
                {
                    if (TryPickFromMoodChain(fbTag, preferredMood, out clip, out usedMood))
                    {
                        usedTag = fbTag;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TryPickFromMoodChain(string tag, WsoMood preferredMood, out VoiceClipData clip, out WsoMood usedMood)
        {
            clip = null;
            usedMood = preferredMood;

            WsoMood[] order = MoodFallbackOrder[preferredMood];
            foreach (WsoMood m in order)
            {
                if (Clips.TryGetValue(m, out var byTag) && byTag.TryGetValue(tag, out var list) && list.Count > 0)
                {
                    int idx = PickNonRepeatingIndex(m + "|" + tag, list.Count);
                    clip = list[idx];
                    usedMood = m;
                    return true;
                }
            }
            return false;
        }

        private static int PickNonRepeatingIndex(string bucketKey, int count)
        {
            if (count <= 1)
                return 0;

            LastVariantByBucket.TryGetValue(bucketKey, out int lastIdx);
            int idx = UnityEngine.Random.Range(0, count);
            if (idx == lastIdx)
                idx = (idx + 1 + UnityEngine.Random.Range(0, count - 1)) % count;
            LastVariantByBucket[bucketKey] = idx;
            return idx;
        }

        private static string FormatSubtitle(List<string> tags)
        {
            if (tags == null || tags.Count == 0)
                return string.Empty;

            var parts = new List<string>(tags.Count);
            foreach (string tag in tags)
            {
                parts.Add(SubtitleLabels.TryGetValue(tag, out string label) ? label : tag.Replace('_', ' '));
            }
            return string.Join(" — ", parts);
        }

        private static bool TryLoadAudioFile(string path, WsoMood mood, string tag, out VoiceClipData clipData)
        {
            clipData = null;
            try
            {
                bool ok;
                float[] mono;
                int sampleRate;
                if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                    ok = DecodeWav(File.ReadAllBytes(path), out mono, out sampleRate);
                else
                    ok = DecodeOggViaUnity(path, out mono, out sampleRate);

                if (!ok || mono == null || mono.Length < 128 || sampleRate < 4000)
                    return false;

                clipData = new VoiceClipData
                {
                    FilePath = path,
                    FileName = Path.GetFileName(path),
                    Mood = mood,
                    Tag = tag,
                    SampleRate = sampleRate,
                    Samples = TrimSilencePcm(mono, sampleRate)
                };
                return clipData.Samples.Length >= 64;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[F15PI Jester WSO] Failed loading voice file '{path}': {ex.Message}");
                return false;
            }
        }

        private static bool TryLoadAudioBytes(byte[] rawBytes, string virtualPath, string fileName, WsoMood mood, string tag, out VoiceClipData clipData)
        {
            clipData = null;
            if (rawBytes == null || rawBytes.Length < 44)
                return false;

            bool ok;
            float[] mono;
            int sampleRate;
            if (fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                ok = DecodeWav(rawBytes, out mono, out sampleRate);
            }
            else
            {
                string tmp = Path.Combine(Path.GetTempPath(), "f15pi_wso_" + Guid.NewGuid().ToString("N") + ".ogg");
                try
                {
                    File.WriteAllBytes(tmp, rawBytes);
                    ok = DecodeOggViaUnity(tmp, out mono, out sampleRate);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }

            if (!ok || mono == null || mono.Length < 128 || sampleRate < 4000)
                return false;

            clipData = new VoiceClipData
            {
                FilePath = virtualPath,
                FileName = fileName,
                Mood = mood,
                Tag = tag,
                SampleRate = sampleRate,
                Samples = TrimSilencePcm(mono, sampleRate)
            };
            return clipData.Samples.Length >= 64;
        }

        private static bool DecodeWav(byte[] bytes, out float[] mono, out int sampleRate)
        {
            mono = null;
            sampleRate = 0;
            if (bytes == null || bytes.Length < 44)
                return false;
            if (Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF" || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
                return false;

            int channels = 1;
            int bitsPerSample = 16;
            int formatCode = 1;
            int dataOffset = -1;
            int dataSize = 0;

            int pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
                int payload = pos + 8;
                if (chunkSize < 0 || payload + chunkSize > bytes.Length)
                    break;

                if (chunkId == "fmt " && chunkSize >= 16)
                {
                    formatCode = BitConverter.ToInt16(bytes, payload);
                    channels = BitConverter.ToInt16(bytes, payload + 2);
                    sampleRate = BitConverter.ToInt32(bytes, payload + 4);
                    bitsPerSample = BitConverter.ToInt16(bytes, payload + 14);
                }
                else if (chunkId == "data")
                {
                    dataOffset = payload;
                    dataSize = chunkSize;
                    break;
                }

                pos = payload + chunkSize + (chunkSize & 1);
            }

            if (dataOffset < 0 || dataSize <= 0 || channels <= 0 || sampleRate <= 0)
                return false;

            int bytesPerSample = Math.Max(1, bitsPerSample / 8);
            int frameSize = bytesPerSample * channels;
            int frameCount = dataSize / frameSize;
            if (frameCount <= 0)
                return false;

            mono = new float[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                float sum = 0f;
                for (int ch = 0; ch < channels; ch++)
                {
                    int off = dataOffset + i * frameSize + ch * bytesPerSample;
                    float sample = 0f;
                    if (formatCode == 1 && bitsPerSample == 16)
                        sample = (float)BitConverter.ToInt16(bytes, off) / 32768f;
                    else if (formatCode == 1 && bitsPerSample == 8)
                        sample = ((float)(int)bytes[off] - 128f) / 128f;
                    else if (formatCode == 1 && bitsPerSample == 24)
                    {
                        int v = bytes[off] | (bytes[off + 1] << 8) | (bytes[off + 2] << 16);
                        if ((v & 0x800000) != 0) v |= -16777216;
                        sample = (float)v / 8388608f;
                    }
                    else if (formatCode == 1 && bitsPerSample == 32)
                        sample = (float)BitConverter.ToInt32(bytes, off) / 2.1474836E+09f;
                    else if (formatCode == 3 && bitsPerSample == 32)
                        sample = BitConverter.ToSingle(bytes, off);

                    sum += sample;
                }
                mono[i] = Mathf.Clamp(sum / channels, -1f, 1f);
            }
            return true;
        }

        private static bool DecodeOggViaUnity(string path, out float[] mono, out int sampleRate)
        {
            mono = null;
            sampleRate = 0;

            string uri = "file:///" + path.Replace('\\', '/');
            using UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(uri, AudioType.OGGVORBIS);
            UnityWebRequestAsyncOperation op = req.SendWebRequest();
            int ticks = 0;
            while (!op.isDone && ticks < 200)
            {
                Thread.Sleep(5);
                ticks++;
            }

            if (!op.isDone || req.result != UnityWebRequest.Result.Success)
                return false;

            AudioClip clip = DownloadHandlerAudioClip.GetContent(req);
            if (clip == null)
                return false;

            try
            {
                sampleRate = clip.frequency;
                int ch = Math.Max(1, clip.channels);
                int samples = clip.samples;
                float[] interleaved = new float[samples * ch];
                if (!clip.GetData(interleaved, 0))
                    return false;

                mono = new float[samples];
                for (int i = 0; i < samples; i++)
                {
                    float sum = 0f;
                    int baseIdx = i * ch;
                    for (int c = 0; c < ch; c++)
                        sum += interleaved[baseIdx + c];
                    mono[i] = Mathf.Clamp(sum / ch, -1f, 1f);
                }
                return true;
            }
            finally
            {
                UnityEngine.Object.Destroy(clip);
            }
        }

        private static float[] TrimSilencePcm(float[] samples, int sampleRate)
        {
            if (samples.Length < 64)
                return samples;

            int FindStart(float t)
            {
                for (int i = 0; i < samples.Length; i++)
                    if (Mathf.Abs(samples[i]) > t) return i;
                return -1;
            }

            int FindEnd(float t)
            {
                for (int i = samples.Length - 1; i >= 0; i--)
                    if (Mathf.Abs(samples[i]) > t) return i;
                return -1;
            }

            int start = FindStart(0.010f);
            int end = FindEnd(0.005f);
            if (start < 0 || end <= start || end - start < sampleRate / 12)
            {
                start = FindStart(0.0045f);
                end = FindEnd(0.0030f);
            }
            if (start < 0 || end <= start)
                return samples;

            int leadPad = Mathf.RoundToInt(sampleRate * 0.024f);
            int tailPad = Mathf.RoundToInt(sampleRate * 0.075f);
            int s = Math.Max(0, start - leadPad);
            int len = Math.Min(samples.Length - 1, end + tailPad) - s + 1;
            if (len <= 0 || len >= samples.Length)
                return samples;

            float[] trimmed = new float[len];
            Array.Copy(samples, s, trimmed, 0, len);
            int fade = Math.Min(len / 4, Mathf.RoundToInt(sampleRate * 0.008f));
            for (int i = 0; i < fade; i++)
            {
                float w = (float)(i + 1) / fade;
                trimmed[i] *= w;
                trimmed[len - 1 - i] *= w;
            }
            return trimmed;
        }

        private static float[] ResampleLinear(float[] src, int srcRate, int dstRate)
        {
            if (srcRate == dstRate || src.Length == 0)
                return src;

            int dstLen = Math.Max(1, Mathf.RoundToInt((float)src.Length * dstRate / srcRate));
            float[] dst = new float[dstLen];
            double ratio = (double)(src.Length - 1) / Math.Max(1, dstLen - 1);
            for (int i = 0; i < dstLen; i++)
            {
                double pos = i * ratio;
                int lo = (int)pos;
                int hi = Math.Min(src.Length - 1, lo + 1);
                dst[i] = Mathf.Lerp(src[lo], src[hi], (float)(pos - lo));
            }
            return dst;
        }

        private static (float[] pttIn, float[] pttOut) GetRadioClicks(int sampleRate)
        {
            if (RadioNoiseCache.TryGetValue(sampleRate, out var cached))
                return cached;

            var rng = new System.Random(150225);
            int inLen = Math.Max(16, Mathf.RoundToInt(sampleRate * 0.018f));
            float[] pttIn = new float[inLen];
            for (int i = 0; i < inLen; i++)
            {
                float t = (float)i / sampleRate;
                float env = Mathf.Exp(-t * 210f);
                float tone = Mathf.Sin(Mathf.PI * 3300f * t) * 0.1f + Mathf.Sin(Mathf.PI * 680f * t) * 0.05f;
                float noise = ((float)rng.NextDouble() * 2f - 1f) * 0.07f;
                pttIn[i] = (tone + noise) * env;
            }

            int outLen = Math.Max(32, Mathf.RoundToInt(sampleRate * 0.048f));
            float[] pttOut = new float[outLen];
            for (int j = 0; j < outLen; j++)
            {
                float u = (float)j / outLen;
                float env = u < 0.15f ? u / 0.15f : Mathf.Exp(-(u - 0.15f) * 5.5f);
                float tailTone = j < sampleRate * 0.006f
                    ? Mathf.Sin(Mathf.PI * 2400f * ((float)j / sampleRate)) * 0.06f
                    : 0f;
                float noise = ((float)rng.NextDouble() * 2f - 1f) * 0.055f;
                pttOut[j] = (noise + tailTone) * env;
            }

            RadioNoiseCache[sampleRate] = (pttIn, pttOut);
            return (pttIn, pttOut);
        }

        private static AudioClip StitchSegments(List<VoiceClipData> segments, bool withRadioClicks)
        {
            if (segments == null || segments.Count == 0)
                return null;

            int sr = segments[0].SampleRate;
            int gapLen = Mathf.RoundToInt(sr * 0.045f);
            float[] pttIn = Array.Empty<float>();
            float[] pttOut = Array.Empty<float>();
            if (withRadioClicks)
                (pttIn, pttOut) = GetRadioClicks(sr);

            var resampled = new List<float[]>(segments.Count);
            int speechLen = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                float[] s = ResampleLinear(segments[i].Samples, segments[i].SampleRate, sr);
                resampled.Add(s);
                speechLen += s.Length;
                if (i < segments.Count - 1)
                    speechLen += gapLen;
            }

            float[] buf = new float[pttIn.Length + speechLen + pttOut.Length];
            int cursor = 0;
            if (pttIn.Length > 0)
            {
                Array.Copy(pttIn, 0, buf, cursor, pttIn.Length);
                cursor += pttIn.Length;
            }
            for (int i = 0; i < resampled.Count; i++)
            {
                float[] s = resampled[i];
                Array.Copy(s, 0, buf, cursor, s.Length);
                cursor += s.Length;
                if (i < resampled.Count - 1)
                    cursor += gapLen;
            }
            if (pttOut.Length > 0)
                Array.Copy(pttOut, 0, buf, cursor, pttOut.Length);

            AudioClip clip = AudioClip.Create("F15PI_WSO_Tx", buf.Length, 1, sr, stream: false);
            clip.SetData(buf, 0);
            return clip;
        }
    }
}
