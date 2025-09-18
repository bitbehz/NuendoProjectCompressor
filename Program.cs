using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Xabe.FFmpeg;
using ATL;
using System.Reflection.Metadata;
using static System.Net.Mime.MediaTypeNames;
using System.Reflection;

namespace NuendoProjectCompressor
{
    class Program
    {
        static string LOG_FILE = $"{Assembly.GetExecutingAssembly().GetName().Name}.log";
        static readonly object _logLock = new();
        static string LogFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, LOG_FILE);

        static async Task<int> Main(string[] args)
        {
            if (args.Length == 0 || args.Contains("-h") || args.Contains("--help"))
            {
                PrintHelp();
                return 0;
            }

            string rootDir = "";
            string action = "";
            string format = "";
            int threads = 1;// Math.Max(Environment.ProcessorCount - 1, 1);

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--threads" && i + 1 < args.Length && int.TryParse(args[i + 1], out var th))
                {
                    threads = Math.Max(1, th);
                    i++;
                }
                else if (string.IsNullOrWhiteSpace(rootDir))
                {
                    rootDir = args[i];
                }
                else if (string.IsNullOrWhiteSpace(action))
                {
                    action = args[i].ToLower();
                }
                else if (string.IsNullOrWhiteSpace(format))
                {
                    format = args[i].ToLower();
                }
            }

            // Validate
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            {
                Log("ERROR: Please specify a valid root directory.\n");
                PrintHelp();
                return 1;
            }
            if (action != "compress" && action != "uncompress")
            {
                Log("ERROR: Action must be 'compress' or 'uncompress'.\n");
                PrintHelp();
                return 1;
            }
            if (action == "compress" && format != "flac" && format != "mp3")
            {
                Log("ERROR: Format must be 'flac' or 'mp3'.\n");
                PrintHelp();
                return 1;
            }

           // Log($"Initializing FFmpeg... (threads={threads})");
            //FFmpeg.SetExecutablesPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg"));

            var projects = FindNuendoProjects(rootDir).ToList();
            Log($"Found {projects.Count} Nuendo projects.");

            int totalProjects = projects.Count;
            int processedProjects = 0;

            Parallel.ForEach(projects, new ParallelOptions { MaxDegreeOfParallelism = threads }, projectDir =>
            {
                int projectIndex = System.Threading.Interlocked.Increment(ref processedProjects);
                Log($"\n[{projectIndex}/{totalProjects}] Processing project: {Path.GetFileName(projectDir)} ...");

                try
                {
                    if (action == "compress")
                        CompressProject(projectDir, format).GetAwaiter().GetResult();
                    else
                        UncompressProject(projectDir).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log($"[ERROR][{projectDir}] {ex}");
                }
            });

            Log("Done.");
            return 0;
        }

        static void PrintHelp()
        {
            Console.WriteLine($@"
NuendoProjectCompressor - Batch compress/uncompress Nuendo project audio

USAGE:
  npc <rootDir> <compress|uncompress> [flac|mp3] [--threads N]

OPTIONS:
  rootDir        Root directory to search for Nuendo projects (required)
  compress       Compress all WAV files to FLAC or MP3 (default: flac)
  uncompress     Uncompress all FLAC/MP3 back to WAV
  flac|mp3       Compression format (default: flac)
  --threads N    Number of parallel project threads (default: CPU-1)
  -h, --help     Show this help

EXAMPLES:
  npc D:\Projects compress flac --threads 4
  npc D:\Projects compress mp3
  npc D:\Projects uncompress

LOGGING:
  All actions and errors are logged to {LOG_FILE} in the app folder.
");
        }

        static IEnumerable<string> FindNuendoProjects(string root)
        {
            //foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            //{
            //    var audioDir = Path.Combine(dir, "Audio");
            //    bool hasAudioDir = Directory.Exists(audioDir);
            //    bool hasNrp = Directory.EnumerateFiles(dir, "*.npr").Any() || Directory.EnumerateFiles(dir, "*.npr.compressed").Any();
            //    if (hasAudioDir && hasNrp)
            //        yield return dir;
            //}

            // Check if root directory itself is a Nuendo project
            if (IsNuendoProject(root))
            {
                yield return root;
                yield break; // Stop here, don't search subdirectories
            }

            // If root is not a project, search subdirectories
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                if (IsNuendoProject(dir))
                    yield return dir;
            }
        }

        static bool IsNuendoProject(string directory)
        {
            var audioDir = Path.Combine(directory, "Audio");
            bool hasAudioDir = Directory.Exists(audioDir);
            bool hasNrp = Directory.EnumerateFiles(directory, "*.npr").Any() ||
                          Directory.EnumerateFiles(directory, "*.npr.compressed").Any();
            return hasAudioDir && hasNrp;
        }

        static bool IsCompressed(string audioDir)
        {
            return !Directory.EnumerateFiles(audioDir, "*.wav").Any();
        }

        static bool IsUncompressed(string audioDir)
        {
            return Directory.EnumerateFiles(audioDir, "*.wav").Any() ;
        }

        static async Task CompressProject(string projectDir, string format)
        {
            string path = Path.GetFileName(projectDir);
            var audioDir = Path.Combine(projectDir, "Audio");
            var compressedExt = format == "flac" ? ".flac" : ".mp3";
            if (IsCompressed(audioDir))
            {
                Log($"Already compressed, skipping: {path}");
                return;
            }

            var wavFiles = Directory.EnumerateFiles(audioDir, "*.wav").ToList();
            if (wavFiles.Count == 0)
            {
                Log($"No .wav files to compress in {path}.");
                return;
            }

            // Sum original size
            long originalTotalBytes = wavFiles.Sum(f => new FileInfo(f).Length);

            int count = 1;
            foreach (var wav in wavFiles)
            {
                string target = Path.ChangeExtension(wav, compressedExt);
                try
                {
                    Log($"Compressing {Path.GetFileName(wav)} ({count}/{wavFiles.Count})");

                    // Read metadata via ATL.NET
                    var track = new ATL.Track(wav);
                    string title = track.Title ?? "";
                    string artist = track.Artist ?? "";
                    string album = track.Album ?? "";

                    // BWF fields (for FLAC, may not be preserved)
                    string originator = track.AdditionalFields.TryGetValue("bext.originator", out var o) ? o : "";
                    string originatorReference = track.AdditionalFields.TryGetValue("bext.originatorReference", out var or) ? or : "";
                    string originationDate = track.AdditionalFields.TryGetValue("bext.originationDate", out var od) ? od : "";
                    string originationTime = track.AdditionalFields.TryGetValue("bext.originationTime", out var ot) ? ot : "";
                    string timeReference = track.AdditionalFields.TryGetValue("bext.timeReference", out var tr) ? tr : "";
                    string version = track.AdditionalFields.TryGetValue("bext.version", out var v) ? v : "";
                    string UMID = track.AdditionalFields.TryGetValue("bext.UMID", out var u) ? u : "";

                    // FFmpeg conversion with metadata
                    var conv = FFmpeg.Conversions.New()
                        .AddParameter($"-i \"{wav}\"")
                        .AddParameter($"-metadata title=\"{title}\"")
                        .AddParameter($"-metadata artist=\"{artist}\"")
                        .AddParameter($"-metadata album=\"{album}\"")
                        .AddParameter(format == "flac" ? "-compression_level 8" : "-q:a 0")
                        .SetOutput(target)
                        .SetOverwriteOutput(true);

                    await conv.Start();

                    // BWF fields (for FLAC)
                    if (format == "flac")
                    {
                        try
                        {
                            var targetTrack = new ATL.Track(target);
                            void AddOrUpdate(string key, string value)
                            {
                                if (!string.IsNullOrEmpty(value))
                                {
                                    if (targetTrack.AdditionalFields.ContainsKey(key))
                                        targetTrack.AdditionalFields[key] = value;
                                    else
                                        targetTrack.AdditionalFields.Add(key, value);
                                }
                            }
                            AddOrUpdate("bext.originator", originator);
                            AddOrUpdate("bext.originatorReference", originatorReference);
                            AddOrUpdate("bext.originationDate", originationDate);
                            AddOrUpdate("bext.originationTime", originationTime);
                            AddOrUpdate("bext.timeReference", timeReference);
                            AddOrUpdate("bext.version", version);
                            AddOrUpdate("bext.UMID", UMID);
                            targetTrack.Save();
                        }
                        catch (Exception ex) { Log($"[WARN][{target}] BWF Metadata copy failed: {ex.Message}"); }
                    }

                    File.Delete(wav);
                    Log($"Compressed {Path.GetFileName(wav)} -> {Path.GetFileName(target)} [{count}/{wavFiles.Count}]");
                    count++;
                }
                catch (Exception ex)
                {
                    Log($"[ERROR][{wav}] Compression failed: {ex}");
                }
            }

            // Sum compressed size
            var compressedFiles = Directory.EnumerateFiles(audioDir, "*" + compressedExt).ToList();
            long compressedTotalBytes = compressedFiles.Sum(f => new FileInfo(f).Length);

            double percent = originalTotalBytes == 0 ? 0.0 : 100.0 * (1.0 - (double)compressedTotalBytes / originalTotalBytes);
            Log($"{path}: Compression reduced size by {percent:F2}% ({originalTotalBytes / (1024 * 1024.0):F1} MB -> {compressedTotalBytes / (1024 * 1024.0):F1} MB)");

            // Rename .npr files to .npr.compressed
            foreach (var npr in Directory.EnumerateFiles(projectDir, "*.npr"))
            {
                try
                {
                    File.Move(npr, npr + ".compressed", overwrite: true);
                }
                catch (Exception ex)
                {
                    Log($"[ERROR][{npr}] Failed to rename: {ex}");
                }
            }

            try
            {
                Directory.Move(projectDir, $"{projectDir}_{format}");
                Log($"{path} successfully compressed and renamed.");
            }
            catch (Exception ex)
            {
                Log($"[ERROR] Failed to rename project directory: {ex.Message}");
            }
        }

        static async Task UncompressProject(string projectDir)
        {
            string path = Path.GetFileName(projectDir);
            var audioDir = Path.Combine(projectDir, "Audio");
            if (IsUncompressed(audioDir))
            {
                Log($"Already uncompressed, skipping: {path}");
                return;
            }

            var files = Directory.EnumerateFiles(audioDir, "*.*")
                .Where(f => f.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (files.Count == 0)
            {
                Log($"No .flac or .mp3 files to uncompress in {path}.");
                return;
            }

            // Sum original compressed size
            long compressedTotalBytes = files.Sum(f => new FileInfo(f).Length);

            int count = 1;
            foreach (var src in files)
            {
                string wavTarget = Path.ChangeExtension(src, ".wav");
                try
                {
                    Log($"Uncompressing {Path.GetFileName(src)} ({count}/{files.Count})");

                    // Copy metadata via ATL.NET
                    var track = new ATL.Track(src);
                    string title = track.Title ?? "";
                    string artist = track.Artist ?? "";
                    string album = track.Album ?? "";

                    string originator = track.AdditionalFields.TryGetValue("bext.originator", out var o) ? o : "";
                    string originatorReference = track.AdditionalFields.TryGetValue("bext.originatorReference", out var or) ? or : "";
                    string originationDate = track.AdditionalFields.TryGetValue("bext.originationDate", out var od) ? od : "";
                    string originationTime = track.AdditionalFields.TryGetValue("bext.originationTime", out var ot) ? ot : "";
                    string timeReference = track.AdditionalFields.TryGetValue("bext.timeReference", out var tr) ? tr : "";
                    string version = track.AdditionalFields.TryGetValue("bext.version", out var v) ? v : "";
                    string UMID = track.AdditionalFields.TryGetValue("bext.UMID", out var u) ? u : "";


                    // Convert
                    var conv = FFmpeg.Conversions.New()
                        .AddParameter($"-i \"{src}\"")
                        .AddParameter($"-metadata title=\"{title}\"")
                        .AddParameter($"-metadata artist=\"{artist}\"")
                        .AddParameter($"-metadata album=\"{album}\"")
                        .SetOutput(wavTarget)
                        .SetOverwriteOutput(true);

                    await conv.Start();

                    // Update WAV metadata if needed (optional: WAV tags are limited)

                    try
                    {
                        var targetTrack = new ATL.Track(wavTarget);
                        void AddOrUpdate(string key, string value)
                        {
                            if (!string.IsNullOrEmpty(value))
                            {
                                if (targetTrack.AdditionalFields.ContainsKey(key))
                                    targetTrack.AdditionalFields[key] = value;
                                else
                                    targetTrack.AdditionalFields.Add(key, value);
                            }
                        }
                        AddOrUpdate("bext.originator", originator);
                        AddOrUpdate("bext.originatorReference", originatorReference);
                        AddOrUpdate("bext.originationDate", originationDate);
                        AddOrUpdate("bext.originationTime", originationTime);
                        AddOrUpdate("bext.timeReference", timeReference);
                        AddOrUpdate("bext.version", version);
                        AddOrUpdate("bext.UMID", UMID);

                        targetTrack.Title = title;
                        targetTrack.Artist = artist;
                        targetTrack.Album = album;
                        targetTrack.Save();
                    }
                    catch (Exception ex) { Log($"[WARN][{wavTarget}] Metadata copy failed: {ex.Message}"); }

                    File.Delete(src);
                    Log($"Uncompressed {Path.GetFileName(src)} -> {Path.GetFileName(wavTarget)} [{count}/{files.Count}]");
                    count++;
                }
                catch (Exception ex)
                {
                    Log($"[ERROR][{src}] Uncompression failed: {ex}");
                }
            }

            // Sum new WAV size
            var wavFiles = Directory.EnumerateFiles(audioDir, "*.wav").ToList();
            long wavTotalBytes = wavFiles.Sum(f => new FileInfo(f).Length);

            double percent = wavTotalBytes == 0 ? 0.0 : 100.0 * ((double)wavTotalBytes / compressedTotalBytes - 1.0);
            Log($"{path}: Uncompression increased size by {percent:F2}% ({compressedTotalBytes / (1024 * 1024.0):F1} MB -> {wavTotalBytes / (1024 * 1024.0):F1} MB)");

            // Restore .npr files
            foreach (var npr in Directory.EnumerateFiles(projectDir, "*.npr.compressed"))
            {
                try
                {
                    string original = Path.Combine(projectDir, Path.GetFileNameWithoutExtension(npr));
                    File.Move(npr, original, overwrite: true);
                }
                catch (Exception ex)
                {
                    Log($"[ERROR][{npr}] Failed to restore: {ex}");
                }
            }
        }

        static void Log(string message)
        {
            string timestamped = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            lock (_logLock)
            {
                Console.WriteLine(message);
                File.AppendAllText(LogFilePath, timestamped + Environment.NewLine);
            }
        }
    }
}