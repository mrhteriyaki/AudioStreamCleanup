using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

using Xabe.FFmpeg;
using static AudioStreamCleanup.MediaFileStreamInfo;

namespace AudioStreamCleanup
{

    public partial class Form1
    {

        private List<MediaFileStreamInfo> MediaList = new List<MediaFileStreamInfo>();

        private int ScanCount = 0;
        private int threadcount = 4;
        private Thread ScanFunctionThread;
        private bool IsProcessing;

        // Settings Registry.
        private const string SettingsRegKey = @"SOFTWARE\MRHSYSTEMS\AudioStreamCleanup";
        private bool LoadingSettings;

        // FFmpeg location (folder containing ffmpeg.exe and ffprobe.exe).
        private const string DefaultFFmpegDir = @"C:\ffmpeg\bin";
        private string FFmpegDir = DefaultFFmpegDir;
        private bool FFmpegReady;
        private string FFmpegExe => Path.Combine(FFmpegDir, "ffmpeg.exe");

        // Page properties.
        private const int RowTop = 15;     // Y position of the first row inside the group box.
        private const int RowHeight = 25;  // Vertical spacing between rows.
        private int RowCount = 1;          // Rows per page - calculated from the group box height.
        private int PageCount = 1;
        private int MaxPageCount;

        // GUI Controls.
        private List<TextBox> TextBoxList = new List<TextBox>();
        private List<TextBox> DefaultAudioStream = new List<TextBox>();
        private List<ComboBox> ComboBoxList = new List<ComboBox>();
        private List<CheckBox> CheckBoxList = new List<CheckBox>();

        // Language preference: first alias is the code shown in the drop down.
        // Files may be tagged with ISO 639-2/B, 639-2/T or 639-1 codes, so all are matched.
        private const string AnyLanguage = "any";
        private static readonly (string Name, string[] Aliases)[] Languages =
        {
            ("English",    new[] { "eng", "en", "english" }),
            ("Japanese",   new[] { "jpn", "ja", "japanese" }),
            ("French",     new[] { "fre", "fra", "fr", "french" }),
            ("German",     new[] { "ger", "deu", "de", "german" }),
            ("Spanish",    new[] { "spa", "es", "spanish" }),
            ("Italian",    new[] { "ita", "it", "italian" }),
            ("Portuguese", new[] { "por", "pt", "portuguese" }),
            ("Russian",    new[] { "rus", "ru", "russian" }),
            ("Chinese",    new[] { "chi", "zho", "zh", "chinese" }),
            ("Korean",     new[] { "kor", "ko", "korean" }),
            ("Hindi",      new[] { "hin", "hi", "hindi" }),
            ("Arabic",     new[] { "ara", "ar", "arabic" }),
            ("Dutch",      new[] { "dut", "nld", "nl", "dutch" }),
            ("Swedish",    new[] { "swe", "sv", "swedish" }),
            ("Norwegian",  new[] { "nor", "nob", "nno", "no", "nb", "nn", "norwegian" }),
            ("Danish",     new[] { "dan", "da", "danish" }),
            ("Finnish",    new[] { "fin", "fi", "finnish" }),
            ("Polish",     new[] { "pol", "pl", "polish" }),
            ("Turkish",    new[] { "tur", "tr", "turkish" }),
            ("Greek",      new[] { "gre", "ell", "el", "greek" }),
            ("Hebrew",     new[] { "heb", "he", "hebrew" }),
            ("Thai",       new[] { "tha", "th", "thai" }),
            ("Vietnamese", new[] { "vie", "vi", "vietnamese" }),
            ("Czech",      new[] { "cze", "ces", "cs", "czech" }),
            ("Hungarian",  new[] { "hun", "hu", "hungarian" }),
        };

        public Form1()
        {
            InitializeComponent();
        }

        #region Startup / settings

        private void Form1_Load(object sender, EventArgs e)
        {
            LoadingSettings = true;
            try
            {
                cmbLanguage.Items.Add(AnyLanguage + " - Any language (best quality)");
                foreach (var lang in Languages)
                {
                    cmbLanguage.Items.Add(lang.Aliases[0] + " - " + lang.Name);
                }

                txtScanLocation.Text = ReadSetting("ScanPath", @"C:\Movies\");
                txtThreads.Text = ReadSetting("Threads", "4");
                chkSkipWriteFailure.Checked = ReadSetting("SkipOnWriteFailure", "False") == bool.TrueString;
                SetLanguageText(ReadSetting("PreferredLanguage", "eng"));
                FFmpegDir = ReadSetting("FFmpegPath", DefaultFFmpegDir);
            }
            finally
            {
                LoadingSettings = false;
            }

            RowCount = CalculateRowCount();
            UpdatePageLabel();

            FFmpegReady = EnsureFFmpeg();
            if (!FFmpegReady)
            {
                lblStatus.Text = "Status: FFmpeg not found - click Scan Folder to locate it.";
            }
        }

        private void SetLanguageText(string code)
        {
            foreach (string item in cmbLanguage.Items)
            {
                if (LanguageCodeFromText(item) == code.ToLowerInvariant())
                {
                    cmbLanguage.SelectedItem = item;
                    return;
                }
            }
            cmbLanguage.Text = code; // custom code typed by the user previously.
        }

        private static string ReadSetting(string name, string defaultValue)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(SettingsRegKey))
                {
                    return key?.GetValue(name, defaultValue)?.ToString() ?? defaultValue;
                }
            }
            catch
            {
                return defaultValue;
            }
        }

        private void SaveSetting(string name, string value)
        {
            if (LoadingSettings) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(SettingsRegKey))
                {
                    key.SetValue(name, value);
                }
            }
            catch
            {
                // Settings are a convenience only - ignore failures.
            }
        }

        /// <summary>
        /// Locates ffmpeg.exe and ffprobe.exe. Checks the saved path, C:\ffmpeg\bin, the
        /// application folder and PATH, then offers to browse for the folder.
        /// </summary>
        private bool EnsureFFmpeg()
        {
            var candidates = new List<string> { FFmpegDir, DefaultFFmpegDir, Application.StartupPath, Path.Combine(Application.StartupPath, "ffmpeg", "bin") };
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            candidates.AddRange(pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim().Trim('"')));

            foreach (string dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (IsValidFFmpegDir(dir))
                {
                    UseFFmpegDir(dir);
                    return true;
                }
            }

            while (true)
            {
                var answer = MessageBox.Show(
                    "FFmpeg was not found." + Environment.NewLine + Environment.NewLine +
                    "This tool needs ffmpeg.exe and ffprobe.exe. Download FFmpeg for Windows and extract it to " + DefaultFFmpegDir +
                    ", or locate the folder containing ffmpeg.exe now." + Environment.NewLine + Environment.NewLine +
                    "Locate the FFmpeg folder now?",
                    "FFmpeg Missing", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
                if (answer != DialogResult.Yes)
                {
                    return false;
                }

                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Select the folder containing ffmpeg.exe and ffprobe.exe";
                    if (dlg.ShowDialog(this) != DialogResult.OK)
                    {
                        continue;
                    }
                    string dir = dlg.SelectedPath;
                    if (!IsValidFFmpegDir(dir) && IsValidFFmpegDir(Path.Combine(dir, "bin")))
                    {
                        dir = Path.Combine(dir, "bin");
                    }
                    if (IsValidFFmpegDir(dir))
                    {
                        UseFFmpegDir(dir);
                        return true;
                    }
                    MessageBox.Show("ffmpeg.exe and ffprobe.exe were not found (or failed to run) in:" + Environment.NewLine + dir, "FFmpeg Missing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void UseFFmpegDir(string dir)
        {
            FFmpegDir = dir;
            FFmpeg.SetExecutablesPath(dir);
            SaveSetting("FFmpegPath", dir);
        }

        private static bool IsValidFFmpegDir(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return false;
                string ffmpeg = Path.Combine(dir, "ffmpeg.exe");
                if (!File.Exists(ffmpeg) || !File.Exists(Path.Combine(dir, "ffprobe.exe"))) return false;

                // Confirm it actually runs.
                var psi = new ProcessStartInfo(ffmpeg, "-hide_banner -version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(10000))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    return p.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Scanning

        private void btnScan_Click(object sender, EventArgs e)
        {
            ScanFolder();
        }

        public void ResetControlLists()
        {
            MaxPageCount = 0;
            PageCount = 1;
            MediaList = new List<MediaFileStreamInfo>();
            TextBoxList.Clear();
            DefaultAudioStream.Clear();
            ComboBoxList.Clear();
            CheckBoxList.Clear();

            gbxMedia.Controls.Clear();
            UpdatePageLabel();
        }

        public void ScanFolder()
        {
            if (!FFmpegReady)
            {
                FFmpegReady = EnsureFFmpeg();
                if (!FFmpegReady) return;
            }

            btnScan.Enabled = false;
            btnProcess.Enabled = false;
            ResetControlLists();

            if (!txtScanLocation.Text.EndsWith(@"\"))
            {
                txtScanLocation.Text = txtScanLocation.Text + @"\";
            }

            string location = txtScanLocation.Text;
            int threads = threadcount;
            ScanFunctionThread = new Thread(() => ScanFunction(location, threads)) { IsBackground = true };
            ScanFunctionThread.Start();
        }

        private void ScanFunction(string Location, int threads)
        {
            try
            {
                var mediaFiles = new List<string>();
                string[] fileTypes = [".avi", ".mp4", ".mkv"];

                InvokeControl(lblStatus, x => x.Text = "Status: Indexing files");
                string lastfile = "";
                try
                {
                    foreach (string MediaFile in Directory.EnumerateFiles(Location, "*", SearchOption.AllDirectories))
                    {
                        lastfile = MediaFile;
                        // Skip / Exclude QNAP Thumbs files.
                        if (MediaFile.Contains(".@__thumb"))
                        {
                            continue;
                        }
                        string ext = Path.GetExtension(MediaFile);
                        if (fileTypes.Any(ft => ft.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                        {
                            mediaFiles.Add(MediaFile);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Failed to get file index on folder: " + Location + Environment.NewLine + "Last file checked:" + lastfile + Environment.NewLine + "Recommend checking for inaccessible directories / corrupt file system." + Environment.NewLine + "Exception: " + ex.ToString(), "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    InvokeControl(lblStatus, x => x.Text = "Status: Indexing failed");
                    return;
                }

                // Split the file list into ranges, one per worker.
                ScanCount = 0;
                var results = new List<MediaFileStreamInfo>();
                threads = Math.Max(1, Math.Min(threads, Math.Max(1, mediaFiles.Count)));
                int itemsPerThread = mediaFiles.Count / threads;
                int remainingItems = mediaFiles.Count % threads;
                var tasks = new List<Task>();
                for (int i = 0; i < threads; i++)
                {
                    int startIndex = i * itemsPerThread;
                    int endIndex = i < threads - 1 ? startIndex + itemsPerThread - 1 : startIndex + itemsPerThread + remainingItems - 1;
                    tasks.Add(Task.Run(() => CheckFileInfoRange(mediaFiles, startIndex, endIndex, results)));
                }
                Task.WaitAll(tasks.ToArray());

                // Sort for a stable, readable order and assign display numbers.
                results.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.filename, b.filename));
                for (int i = 0; i < results.Count; i++)
                {
                    results[i].index = i + 1;
                }

                InvokeControl(lblStatus, x => x.Text = "Status: Loading GUI controls.");
                Invoke(new MethodInvoker(() =>
                {
                    MediaList = results;
                    BuildMediaControls(Location);
                    PageCount = 1;
                    RecalculatePages();
                    ShowPage();
                    lblStatus.Text = "Status: Scanning Complete - " + MediaList.Count + " file(s) with multiple audio streams";
                }));
            }
            catch (ObjectDisposedException)
            {
                // Form closed during scan.
            }
            catch (InvalidOperationException) when (IsDisposed)
            {
                // Form closed during scan.
            }
            finally
            {
                try
                {
                    if (!IsDisposed)
                    {
                        InvokeControl(btnScan, x => x.Enabled = true);
                        InvokeControl(btnProcess, x => x.Enabled = true);
                    }
                }
                catch (Exception)
                {
                    // Form closed during scan.
                }
            }
        }

        private async Task CheckFileInfoRange(List<string> files, int startIndex, int endIndex, List<MediaFileStreamInfo> results)
        {
            for (int i = startIndex; i <= endIndex; i++)
            {
                string file = files[i];
                int done = Interlocked.Increment(ref ScanCount);
                InvokeControl(lblStatus, x => x.Text = "Status: Scanning (" + done + "/" + files.Count + ")");

                while (true)
                {
                    try
                    {
                        if (!File.Exists(file))
                        {
                            break; // File deleted since initial scan, skip.
                        }

                        var MediaInfo = await FFmpeg.GetMediaInfo(file);
                        if (MediaInfo.AudioStreams.Count() > 1)
                        {
                            var tmpMFSI = new MediaFileStreamInfo { filename = file, Duration = MediaInfo.Duration };
                            foreach (var AStream in MediaInfo.AudioStreams)
                            {
                                tmpMFSI.AudioStreams.Add(new AudioStreamInfo
                                {
                                    Index = AStream.Index,
                                    Codec = AStream.Codec,
                                    Bitrate = AStream.Bitrate,
                                    Channels = AStream.Channels,
                                    Language = AStream.Language,
                                });
                            }
                            lock (results)
                            {
                                results.Add(tmpMFSI);
                            }
                        }
                        break;
                    }
                    catch (Exception ex)
                    {
                        // FFMPEG unable to probe file for information.
                        // Exception has occurred on older versions of ffmpeg.
                        if (MessageBox.Show("Unable to check stream information from: " + file + Environment.NewLine + "Recommend updating FFMPEG." + Environment.NewLine + ex.Message + Environment.NewLine + Environment.NewLine + "Retry?", "Error", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                        {
                            break;
                        }
                    }
                }
            }
        }

        /// <summary>Creates the row controls for every scanned file. Must run on the UI thread.</summary>
        private void BuildMediaControls(string Location)
        {
            string preferred = GetPreferredLanguage();
            for (int i = 0; i < MediaList.Count; i++)
            {
                var MFile = MediaList[i];

                var TxtBox = new TextBox();
                TxtBox.Location = new Point(10, 0);
                TxtBox.ReadOnly = true;
                TxtBox.Width = 600;
                TxtBox.Text = MFile.filename.Substring(Location.Length);
                TextBoxList.Add(TxtBox);

                // Display default audio stream.
                var DATxtBox = new TextBox();
                DATxtBox.Location = new Point(TxtBox.Left + TxtBox.Width + 10, 0);
                DATxtBox.ReadOnly = true;
                DATxtBox.Width = 250;
                DATxtBox.Text = MFile.AudioStreams[0].SummaryName();
                DefaultAudioStream.Add(DATxtBox);

                var ComBox = new ComboBox();
                ComBox.DropDownStyle = ComboBoxStyle.DropDownList; // prevent free text (SelectedIndex -1).
                ComBox.Location = new Point(DATxtBox.Left + DATxtBox.Width + 10, 0);
                ComBox.Width = 250;
                foreach (var AStream in MFile.AudioStreams)
                    ComBox.Items.Add(AStream.SummaryName());
                ComBox.SelectedIndex = PickDefaultStream(MFile, preferred);
                ComboBoxList.Add(ComBox);

                var CheckBox = new CheckBox();
                CheckBox.Name = "chkbox" + MFile.index;
                CheckBox.Text = MFile.index.ToString();
                CheckBox.Tag = i; // position in MediaList / ComboBoxList.
                CheckBox.Location = new Point(ComBox.Left + ComBox.Width + 10, 0);
                CheckBoxList.Add(CheckBox);
            }
        }

        #endregion

        #region Language preference

        private string GetPreferredLanguage()
        {
            string code = LanguageCodeFromText(cmbLanguage.Text);
            return string.IsNullOrEmpty(code) ? AnyLanguage : code;
        }

        private static string LanguageCodeFromText(string text)
        {
            return (text ?? "").Split('-')[0].Trim().ToLowerInvariant();
        }

        private static bool IsUntagged(string language)
        {
            return string.IsNullOrWhiteSpace(language) || language.Trim().Equals("und", StringComparison.OrdinalIgnoreCase);
        }

        private static bool LanguageMatches(string streamLanguage, string preferred)
        {
            if (preferred == AnyLanguage) return true;
            string s = streamLanguage.Trim().ToLowerInvariant();
            if (s == preferred) return true;
            foreach (var lang in Languages)
            {
                if (lang.Aliases.Contains(preferred))
                {
                    return lang.Aliases.Contains(s);
                }
            }
            return false;
        }

        /// <summary>
        /// Picks the best audio stream in the preferred language (untagged streams are also considered).
        /// Lossless/bitstream (DTS / TrueHD) first, then highest channel count, then highest bitrate.
        /// </summary>
        private static int PickDefaultStream(MediaFileStreamInfo MFile, string preferred)
        {
            int selected = 0; // Default audio track if none auto-matched.
            int count = -1;
            int channels = 0;
            int bitrate = 0;

            foreach (var AStream in MFile.AudioStreams)
            {
                count += 1;
                if (!IsUntagged(AStream.Language) && !LanguageMatches(AStream.Language, preferred))
                {
                    continue; // skip non preferred language audio.
                }

                string codec = (AStream.Codec ?? "").ToLowerInvariant();
                if (AStream.Bitrate == 0L && !codec.Contains("aac") && !codec.Contains("ac3"))
                {
                    // Matched to bitstream protocol - DTS / TrueHD
                    selected = count;
                    break;
                }

                // Preference by highest channel count
                else if (AStream.Channels > channels)
                {
                    channels = AStream.Channels;
                    bitrate = (int)AStream.Bitrate;
                    selected = count;
                    continue;
                }

                // if channel count matches, check for highest bitrate.
                else if (AStream.Channels == channels)
                {
                    if (AStream.Bitrate == 0L)
                    {
                        selected = count;
                    }
                    else if (bitrate == 0)
                    {
                        // existing track has no reported bitrate, skip compare.
                        continue;
                    }
                    else if (AStream.Bitrate > bitrate)
                    {
                        bitrate = (int)AStream.Bitrate;
                        selected = count;
                    }
                }
            }
            return selected;
        }

        private void cmbLanguage_TextChanged(object sender, EventArgs e)
        {
            if (LoadingSettings) return;
            string preferred = GetPreferredLanguage();
            SaveSetting("PreferredLanguage", preferred);

            // Re-apply the automatic selection to the scanned list.
            for (int i = 0; i < ComboBoxList.Count && i < MediaList.Count; i++)
            {
                ComboBoxList[i].SelectedIndex = PickDefaultStream(MediaList[i], preferred);
            }
        }

        #endregion

        #region Paging

        private int CalculateRowCount()
        {
            return Math.Max(1, (gbxMedia.ClientSize.Height - RowTop) / RowHeight);
        }

        private void RecalculatePages()
        {
            MaxPageCount = (TextBoxList.Count + RowCount - 1) / RowCount;
            if (PageCount > MaxPageCount) PageCount = Math.Max(1, MaxPageCount);
            if (PageCount < 1) PageCount = 1;
        }

        private void gbxMedia_Resize(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Minimized || TextBoxList == null)
            {
                return;
            }

            int newRowCount = CalculateRowCount();
            if (newRowCount == RowCount)
            {
                return;
            }

            // Keep the first visible item on screen after resizing.
            int firstItem = (PageCount - 1) * RowCount;
            RowCount = newRowCount;
            PageCount = firstItem / RowCount + 1;
            RecalculatePages();
            ShowPage();
        }

        /// <summary>Shows the rows for the current page. Must run on the UI thread.</summary>
        private void ShowPage()
        {
            int start = (PageCount - 1) * RowCount;
            int end = Math.Min(start + RowCount, TextBoxList.Count);

            gbxMedia.SuspendLayout();
            gbxMedia.Controls.Clear();
            for (int i = start; i < end; i++)
            {
                int y = RowTop + (i - start) * RowHeight;
                TextBoxList[i].Top = y;
                DefaultAudioStream[i].Top = y;
                ComboBoxList[i].Top = y;
                CheckBoxList[i].Top = y;
                gbxMedia.Controls.Add(TextBoxList[i]);
                gbxMedia.Controls.Add(DefaultAudioStream[i]);
                gbxMedia.Controls.Add(ComboBoxList[i]);
                gbxMedia.Controls.Add(CheckBoxList[i]);
            }
            gbxMedia.ResumeLayout();
            UpdatePageLabel();
        }

        private void UpdatePageLabel()
        {
            lblPage.Text = "Page: " + (MaxPageCount == 0 ? 0 : PageCount) + "/" + MaxPageCount;
        }

        private void btnNextPage_Click(object sender, EventArgs e)
        {
            if (PageCount < MaxPageCount)
            {
                PageCount += 1;
                ShowPage();
            }
        }

        private void btnPreviousPage_Click(object sender, EventArgs e)
        {
            if (PageCount > 1)
            {
                PageCount -= 1;
                ShowPage();
            }
        }

        #endregion

        #region Processing

        private enum FailureAction { Retry, Skip, Abort }

        /// <summary>
        /// Handles a write failure. With "Skip file on write failure" checked the file is skipped
        /// without prompting; otherwise the user chooses Abort / Retry / Ignore (skip).
        /// </summary>
        private FailureAction HandleWriteFailure(string message, Exception ex)
        {
            if (chkSkipWriteFailure.Checked)
            {
                return FailureAction.Skip;
            }

            var result = MessageBox.Show(
                message + Environment.NewLine + ex.Message + Environment.NewLine + Environment.NewLine +
                "Abort = stop processing, Retry = try again, Ignore = skip this file.",
                "Write Failure", MessageBoxButtons.AbortRetryIgnore, MessageBoxIcon.Warning);
            switch (result)
            {
                case DialogResult.Retry: return FailureAction.Retry;
                case DialogResult.Ignore: return FailureAction.Skip;
                default: return FailureAction.Abort;
            }
        }

        /// <summary>Runs a file operation, retrying / skipping per the write failure setting.</summary>
        private bool TryFileOperation(Action operation, string failureMessage, List<string> skipped, ref bool abort)
        {
            while (true)
            {
                try
                {
                    operation();
                    return true;
                }
                catch (Exception ex)
                {
                    switch (HandleWriteFailure(failureMessage, ex))
                    {
                        case FailureAction.Retry:
                            continue;
                        case FailureAction.Abort:
                            abort = true;
                            break;
                    }
                    skipped.Add(failureMessage + " (" + ex.Message + ")");
                    return false;
                }
            }
        }

        private static void DeleteFileForce(string path)
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }

        private async void btnProcess_Click(object sender, EventArgs e)
        {
            var ProcessIndexList = CheckBoxList.Where(c => c.Checked).Select(c => (int)c.Tag).ToList();
            if (ProcessIndexList.Count == 0)
            {
                MessageBox.Show("No files selected.", "Process", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            bool ShowFFMPEG = MessageBox.Show("Show FFMPEG Output?", "Show FFMPEG", MessageBoxButtons.YesNo) == DialogResult.Yes;

            IsProcessing = true;
            btnProcess.Enabled = false;
            btnScan.Enabled = false;
            cmbLanguage.Enabled = false;

            var skipped = new List<string>();
            int completed = 0;
            bool abort = false;
            int Counter = 0;

            try
            {
                foreach (var IndexInt in ProcessIndexList)
                {
                    if (abort) break;
                    Counter += 1;

                    var media = MediaList[IndexInt];
                    var selectedStream = media.AudioStreams[ComboBoxList[IndexInt].SelectedIndex];
                    string original = media.filename;

                    if (original.ToLower().Contains(".tmp."))
                    {
                        skipped.Add(original + " - temp file, skipped");
                        continue;
                    }
                    if (!File.Exists(original))
                    {
                        skipped.Add(original + " - file no longer exists");
                        continue;
                    }

                    string withoutExt = Path.Combine(Path.GetDirectoryName(original) ?? "", Path.GetFileNameWithoutExtension(original));
                    string ext = Path.GetExtension(original);
                    string tmpfilename = withoutExt + ".tmp" + ext;
                    string oldfile = original + ".old";

                    lblStatus.Text = "Status: Processing (" + Counter + "/" + ProcessIndexList.Count + ") " + original;

                    // Clear any previous tmp file, then test write access to the directory.
                    if (!TryFileOperation(() =>
                        {
                            DeleteFileForce(tmpfilename);
                            using (var TestWriteFile = new StreamWriter(tmpfilename))
                            {
                                TestWriteFile.WriteLine("test");
                            }
                            File.Delete(tmpfilename);
                        }, "Write access test failed: " + tmpfilename, skipped, ref abort))
                    {
                        continue;
                    }

                    // Generate new file: keep all video, the selected audio, all subtitles and attachments (fonts).
                    string arguments = "-hide_banner -i \"" + original + "\" -map 0:v -map 0:" + selectedStream.Index +
                                       " -map 0:s? -map 0:t? -c copy \"" + tmpfilename + "\"";
                    var psi = new ProcessStartInfo(FFmpegExe, arguments) { WorkingDirectory = FFmpegDir };
                    if (!ShowFFMPEG)
                    {
                        psi.UseShellExecute = false;
                        psi.CreateNoWindow = true;
                    }

                    int exitCode;
                    try
                    {
                        exitCode = await Task.Run(() =>
                        {
                            using (var ConvertProcess = Process.Start(psi))
                            {
                                ConvertProcess.WaitForExit();
                                return ConvertProcess.ExitCode;
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        exitCode = -1;
                        skipped.Add(original + " - failed to start ffmpeg: " + ex.Message);
                    }

                    // Validate the new file before replacing anything.
                    string validationError = null;
                    if (exitCode != 0)
                    {
                        validationError = "ffmpeg exited with code " + exitCode;
                    }
                    else if (!File.Exists(tmpfilename) || new FileInfo(tmpfilename).Length == 0)
                    {
                        validationError = "output file was not created";
                    }
                    else
                    {
                        try
                        {
                            var ValidateFileInfo = await FFmpeg.GetMediaInfo(tmpfilename);
                            var newAudio = ValidateFileInfo.AudioStreams.FirstOrDefault();
                            if (newAudio == null)
                            {
                                validationError = "output has no audio stream";
                            }
                            else if ((newAudio.Codec ?? "") != (selectedStream.Codec ?? ""))
                            {
                                validationError = "audio codec mismatch (" + newAudio.Codec + " vs " + selectedStream.Codec + ")";
                            }
                            else if (media.Duration.TotalSeconds > 0 && ValidateFileInfo.Duration.TotalSeconds < media.Duration.TotalSeconds * 0.9)
                            {
                                validationError = "output is shorter than the original (" + ValidateFileInfo.Duration + " vs " + media.Duration + ")";
                            }
                        }
                        catch (Exception ex)
                        {
                            validationError = "unable to read output: " + ex.Message;
                        }
                    }

                    if (validationError != null)
                    {
                        try { DeleteFileForce(tmpfilename); } catch { }
                        skipped.Add(original + " - conversion failed: " + validationError);
                        if (!chkSkipWriteFailure.Checked)
                        {
                            MessageBox.Show("Conversion failure of: " + original + Environment.NewLine + validationError + Environment.NewLine + "Executed: ffmpeg " + arguments, "Conversion Failure", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                        continue;
                    }

                    // Rename existing file to .old
                    if (!TryFileOperation(() =>
                        {
                            DeleteFileForce(oldfile);
                            File.Move(original, oldfile);
                        }, "Unable to rename original file: " + original, skipped, ref abort))
                    {
                        try { DeleteFileForce(tmpfilename); } catch { }
                        continue;
                    }

                    // Move new file into place; restore the original if this fails.
                    if (!TryFileOperation(() => File.Move(tmpfilename, original), "Unable to replace file: " + original, skipped, ref abort))
                    {
                        try
                        {
                            File.Move(oldfile, original);
                            DeleteFileForce(tmpfilename);
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("Unable to restore original file." + Environment.NewLine + "Original: " + oldfile + Environment.NewLine + "New: " + tmpfilename + Environment.NewLine + ex.Message, "Restore Failure", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                        continue;
                    }

                    // Delete the original. On skip the .old file is left behind.
                    TryFileOperation(() => DeleteFileForce(oldfile), "Unable to delete old file (left in place): " + oldfile, skipped, ref abort);
                    completed += 1;
                }
            }
            finally
            {
                IsProcessing = false;
                btnProcess.Enabled = true;
                btnScan.Enabled = true;
                cmbLanguage.Enabled = true;
            }

            lblStatus.Text = "Status: " + (abort ? "Aborted" : "Completed") + " - " + completed + " processed, " + skipped.Count + " skipped/failed";

            if (skipped.Count > 0)
            {
                string summary = string.Join(Environment.NewLine, skipped.Take(30));
                if (skipped.Count > 30) summary += Environment.NewLine + "... and " + (skipped.Count - 30) + " more.";
                MessageBox.Show(summary, "Skipped / Failed Files", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            // Reset gui controls.
            ResetControlLists();
        }

        #endregion

        public void InvokeControl<T>(T Control, Action<T> Action) where T : Control
        {
            if (Control.InvokeRequired)
            {
                try
                {
                    Control.Invoke(new Action<T, Action<T>>(InvokeControl), new object[] { Control, Action });
                }
                catch (Exception)
                {
                    // Control disposed (form closing).
                }
            }
            else
            {
                Action(Control);
            }
        }

        private void btnCheckNone_Click(object sender, EventArgs e)
        {
            foreach (var chkbox in CheckBoxList)
                chkbox.Checked = false;
        }

        private void btnCheckAll_Click(object sender, EventArgs e)
        {
            foreach (var chkbox in CheckBoxList)
                chkbox.Checked = true;
        }

        private void txtScanLocation_TextChanged(object sender, EventArgs e)
        {
            SaveSetting("ScanPath", txtScanLocation.Text);
        }

        private void gbxMedia_Enter(object sender, EventArgs e)
        {

        }

        private void txtThreads_TextChanged(object sender, EventArgs e)
        {
            if (int.TryParse(txtThreads.Text, out int value) && value >= 1 && value <= 64)
            {
                threadcount = value;
                SaveSetting("Threads", value.ToString());
            }
        }

        private void chkSkipWriteFailure_CheckedChanged(object sender, EventArgs e)
        {
            SaveSetting("SkipOnWriteFailure", chkSkipWriteFailure.Checked.ToString());
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (IsProcessing && MessageBox.Show("Processing is in progress. The current ffmpeg run will continue in the background and may leave a .tmp file." + Environment.NewLine + "Close anyway?", "Processing", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                e.Cancel = true;
            }
            // Scan thread is a background thread and ends with the process.
        }
    }


    public class MediaFileStreamInfo
    {
        public string filename { get; set; }
        public int index { get; set; }
        public TimeSpan Duration { get; set; }
        public List<AudioStreamInfo> AudioStreams { get; set; } = new List<AudioStreamInfo>();
        public class AudioStreamInfo
        {
            public int Index { get; set; }
            public string Codec { get; set; }
            public int Channels { get; set; }
            public long Bitrate { get; set; }
            public string Language { get; set; }

            public string SummaryName()
            {
                string DisplayName = Index + ": " + Language + " - " + Codec + " - Channels:" + Channels;
                if (!(Bitrate == 0L))
                {
                    DisplayName = DisplayName + " - Bitrate:" + Bitrate;
                }
                return DisplayName;
            }
        }
    }
}
