using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace SoundboardApp;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

public sealed class SoundEntry
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
    public string FilePath { get; set; } = "";
}

internal sealed class MciClip
{
    public string Alias { get; }
    public bool IsPaused { get; set; }

    public MciClip(string alias) => Alias = alias;
}

public sealed class MainForm : Form
{
    private const int WM_HOTKEY = 0x0312;
    private const int MOD_ALT = 0x0001;
    private const int MOD_CONTROL = 0x0002;
    private const int MOD_SHIFT = 0x0004;
    private const int MOD_WIN = 0x0008;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("winmm.dll")]
    private static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint waveOutGetDevCaps(IntPtr uDeviceID, ref WAVEOUTCAPS pwoc, uint cbwoc);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendString(string command, StringBuilder? returnValue, int returnLength, IntPtr winHandle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEOUTCAPS
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
        public uint dwSupport;
    }

    private readonly string _baseDir = AppContext.BaseDirectory;
    private readonly string _soundsDir;
    private readonly string _iniPath;

    private readonly List<SoundEntry> _entries = new();
    private readonly List<MciClip> _activeClips = new();
    private readonly Dictionary<int, SoundEntry> _hotkeyMap = new();
    private readonly List<string> _devices;

    private bool _overlapSounds = true;
    private string _firstDevice = "";
    private string _secondDevice = "";
    private int _firstVolume = 100;
    private int _secondVolume = 100;
    private int _masterVolume = 100;

    private readonly Label _volIcon;
    private readonly TrackBar _volSlider;
    private readonly DataGridView _grid;
    private readonly Button _addBtn;
    private readonly Button _remBtn;
    private readonly Button _settingsBtn;
    private readonly Button _stopBtn;
    private readonly Button _pauseBtn;
    private readonly Button _playBtn;
    private SettingsForm? _settingsForm;
    private int _nextHotkeyId = 1;
    private int _aliasCounter = 1;

    public MainForm()
    {
        _soundsDir = Path.Combine(_baseDir, "Sounds");
        _iniPath = Path.Combine(_baseDir, "Soundboard.ini");
        Directory.CreateDirectory(_soundsDir);

        _devices = GetOutputDevices();
        if (_devices.Count == 0)
            _devices.Add("Default Output");

        LoadSettings();
        LoadOrSeedEntries();

        Text = "Sounds";
        BackColor = System.Drawing.Color.White;
        Font = new Font("Segoe UI", 9F);
        ClientSize = new Size(350, 500);
        MinimumSize = new Size(360, 320);

        _volIcon = new Label
        {
            Text = "🔊",
            AutoSize = false,
            Size = new Size(20, 20),
            Location = new Point(216, 5),
            TextAlign = ContentAlignment.MiddleCenter
        };

        _volSlider = new TrackBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Clamp(_masterVolume, 0, 100),
            TickFrequency = 10,
            AutoSize = false,
            Size = new Size(106, 22),
            Location = new Point(238, 3)
        };
        _volSlider.ValueChanged += (_, _) =>
        {
            _masterVolume = _volSlider.Value;
            ApplyVolumesToClips();
            SaveSettings();
        };

        _grid = new DataGridView
        {
            Location = new Point(0, 28),
            Size = new Size(350, 430),
            BackgroundColor = System.Drawing.Color.White,
            BorderStyle = BorderStyle.None,
            GridColor = System.Drawing.Color.FromArgb(200, 200, 200),
            CellBorderStyle = DataGridViewCellBorderStyle.Single,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None
        };
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Name", Width = 174, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Keys", Width = 172, ReadOnly = true });
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex < _entries.Count)
                PlayEntry(_entries[e.RowIndex]);
        };
        _grid.CellMouseDown += OnGridCellMouseDown;

        _addBtn = new Button { Text = "≡+", Size = new Size(34, 26), Location = new Point(6, 466), FlatStyle = FlatStyle.Standard };
        _addBtn.Click += (_, _) => AddSoundEntry();

        _remBtn = new Button { Text = "≡×", Size = new Size(34, 26), Location = new Point(44, 466), FlatStyle = FlatStyle.Standard };
        _remBtn.Click += (_, _) => RemoveSelectedEntry();

        _settingsBtn = new Button { Text = "Settings", Size = new Size(66, 26), Location = new Point(84, 466) };
        _settingsBtn.Click += (_, _) => OpenSettings();

        _stopBtn = new Button { Text = "⏹", Size = new Size(28, 28), Location = new Point(256, 464) };
        _stopBtn.Click += (_, _) => StopAllSounds();

        _pauseBtn = new Button { Text = "⏸", Size = new Size(28, 28), Location = new Point(288, 464) };
        _pauseBtn.Click += (_, _) => PauseOrResumeSounds();

        _playBtn = new Button { Text = "▶", Size = new Size(28, 28), Location = new Point(320, 464) };
        _playBtn.Click += (_, _) => PlaySelectedRow();

        Controls.AddRange(new Control[]
        {
            _volIcon, _volSlider, _grid,
            _addBtn, _remBtn, _settingsBtn,
            _stopBtn, _pauseBtn, _playBtn
        });

        Resize += (_, _) => LayoutControls();
        FormClosing += (_, _) =>
        {
            UnregisterAllHotkeys();
            StopAllSounds();
            SaveSettings();
        };

        LayoutControls();
        RefreshGrid();
        RegisterAllHotkeys();
    }

    private void LayoutControls()
    {
        int w = ClientSize.Width;
        int h = ClientSize.Height;

        _volSlider.SetBounds(Math.Max(120, w - 112), 3, 104, 22);
        _volIcon.SetBounds(Math.Max(98, w - 134), 5, 20, 20);

        int gridH = Math.Max(80, h - 70);
        _grid.SetBounds(0, 28, w, gridH);
        if (_grid.Columns.Count >= 2)
        {
            int col1 = Math.Max(120, (int)(w * 0.50));
            int col2 = Math.Max(110, w - col1 - 4);
            _grid.Columns[0].Width = col1;
            _grid.Columns[1].Width = col2;
        }

        int btnY = h - 36;
        _addBtn.SetBounds(6, btnY, 34, 26);
        _remBtn.SetBounds(44, btnY, 34, 26);
        _settingsBtn.SetBounds(84, btnY, 66, 26);

        _stopBtn.SetBounds(Math.Max(160, w - 94), btnY - 2, 28, 28);
        _pauseBtn.SetBounds(Math.Max(192, w - 62), btnY - 2, 28, 28);
        _playBtn.SetBounds(Math.Max(224, w - 30), btnY - 2, 28, 28);
    }

    private void RefreshGrid()
    {
        int currentRow = _grid.CurrentRow?.Index ?? -1;
        _grid.Rows.Clear();
        foreach (var entry in _entries)
        {
            _grid.Rows.Add(entry.Name, entry.Key);
        }
        if (currentRow >= 0 && currentRow < _grid.Rows.Count)
        {
            _grid.CurrentCell = _grid.Rows[currentRow].Cells[0];
        }
    }

    private void AddSoundEntry()
    {
        using var ofd = new OpenFileDialog
        {
            InitialDirectory = _soundsDir,
            Filter = "Audio Files (*.mp3;*.wav;*.m4a;*.wma;*.aac)|*.mp3;*.wav;*.m4a;*.wma;*.aac|All Files (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) != DialogResult.OK)
            return;

        string baseName = Path.GetFileNameWithoutExtension(ofd.FileName);
        string? key = PromptText("Assign Key", "Enter key (e.g. NUMPAD1, F5, Ctrl+Alt+1):", "");
        if (key is null)
            return;

        _entries.Add(new SoundEntry
        {
            Name = baseName,
            Key = key.Trim(),
            FilePath = ofd.FileName
        });
        SaveEntries();
        RefreshGrid();
        RegisterAllHotkeys();
    }

    private void RemoveSelectedEntry()
    {
        int idx = _grid.CurrentRow?.Index ?? -1;
        if (idx < 0 || idx >= _entries.Count)
            return;
        _entries.RemoveAt(idx);
        SaveEntries();
        RefreshGrid();
        RegisterAllHotkeys();
    }

    private void OnGridCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.RowIndex >= _entries.Count)
            return;

        _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
        var entry = _entries[e.RowIndex];

        var menu = new ContextMenuStrip();
        menu.Items.Add("Play", null, (_, _) => PlayEntry(entry));
        menu.Items.Add("Assign Audio File...", null, (_, _) =>
        {
            using var ofd = new OpenFileDialog
            {
                InitialDirectory = _soundsDir,
                Filter = "Audio Files (*.mp3;*.wav;*.m4a;*.wma;*.aac)|*.mp3;*.wav;*.m4a;*.wma;*.aac|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) == DialogResult.OK)
            {
                entry.FilePath = ofd.FileName;
                SaveEntries();
            }
        });
        menu.Items.Add("Set Key...", null, (_, _) =>
        {
            string? k = PromptText("Set Key", "Enter key name (e.g. NUMPAD9, F4, Ctrl+Alt+1):", entry.Key);
            if (k is not null)
            {
                entry.Key = k.Trim();
                SaveEntries();
                RefreshGrid();
                RegisterAllHotkeys();
            }
        });
        menu.Items.Add("Rename...", null, (_, _) =>
        {
            string? n = PromptText("Rename Sound", "Enter sound name:", entry.Name);
            if (!string.IsNullOrWhiteSpace(n))
            {
                entry.Name = n.Trim();
                SaveEntries();
                RefreshGrid();
            }
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Remove", null, (_, _) =>
        {
            _entries.Remove(entry);
            SaveEntries();
            RefreshGrid();
            RegisterAllHotkeys();
        });

        menu.Show(_grid, _grid.PointToClient(Cursor.Position));
    }

    private void PlaySelectedRow()
    {
        int idx = _grid.CurrentRow?.Index ?? -1;
        if (idx >= 0 && idx < _entries.Count)
            PlayEntry(_entries[idx]);
    }

    private void PlayEntry(SoundEntry entry)
    {
        string path = entry.FilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            path = ResolveSoundFile(entry.Name) ?? "";
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            MessageBox.Show(
                this,
                $"No audio file found for \"{entry.Name}\".\nRight-click the row and choose \"Assign Audio File...\" or place a matching file in:\n{_soundsDir}",
                "Missing Sound File",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (!_overlapSounds)
            StopAllSounds();

        double masterFactor = _masterVolume / 100.0;
        int vol1 = (int)Math.Clamp((_firstVolume / 100.0) * masterFactor * 1000, 0, 1000);
        if (vol1 > 0)
            SpawnMciClip(path, vol1);

        int vol2 = (int)Math.Clamp((_secondVolume / 100.0) * masterFactor * 1000, 0, 1000);
        if (!string.Equals(_firstDevice, _secondDevice, StringComparison.OrdinalIgnoreCase) && vol2 > 0)
            SpawnMciClip(path, vol2);
    }

    private void SpawnMciClip(string filePath, int mciVolume)
    {
        CleanupFinishedClips();
        string alias = $"snd_{_aliasCounter++}";
        string quotedPath = filePath.Replace("\"", "");

        int errOpen = mciSendString($"open \"{quotedPath}\" alias {alias}", null, 0, IntPtr.Zero);
        if (errOpen != 0)
            return;

        mciSendString($"setaudio {alias} volume to {mciVolume}", null, 0, IntPtr.Zero);
        int errPlay = mciSendString($"play {alias}", null, 0, IntPtr.Zero);
        if (errPlay != 0)
        {
            mciSendString($"close {alias}", null, 0, IntPtr.Zero);
            return;
        }

        _activeClips.Add(new MciClip(alias));
    }

    private void CleanupFinishedClips()
    {
        var sb = new StringBuilder(64);
        for (int i = _activeClips.Count - 1; i >= 0; i--)
        {
            var clip = _activeClips[i];
            if (clip.IsPaused)
                continue;
            sb.Clear();
            mciSendString($"status {clip.Alias} mode", sb, sb.Capacity, IntPtr.Zero);
            string mode = sb.ToString().Trim();
            if (string.Equals(mode, "stopped", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(mode))
            {
                mciSendString($"close {clip.Alias}", null, 0, IntPtr.Zero);
                _activeClips.RemoveAt(i);
            }
        }
    }

    private void ApplyVolumesToClips()
    {
        double masterFactor = _masterVolume / 100.0;
        int vol1 = (int)Math.Clamp((_firstVolume / 100.0) * masterFactor * 1000, 0, 1000);
        foreach (var clip in _activeClips)
        {
            mciSendString($"setaudio {clip.Alias} volume to {vol1}", null, 0, IntPtr.Zero);
        }
    }

    private void StopAllSounds()
    {
        foreach (var clip in _activeClips)
        {
            mciSendString($"stop {clip.Alias}", null, 0, IntPtr.Zero);
            mciSendString($"close {clip.Alias}", null, 0, IntPtr.Zero);
        }
        _activeClips.Clear();
    }

    private void PauseOrResumeSounds()
    {
        foreach (var clip in _activeClips)
        {
            if (!clip.IsPaused)
            {
                mciSendString($"pause {clip.Alias}", null, 0, IntPtr.Zero);
                clip.IsPaused = true;
            }
            else
            {
                mciSendString($"resume {clip.Alias}", null, 0, IntPtr.Zero);
                clip.IsPaused = false;
            }
        }
    }

    private string? ResolveSoundFile(string baseName)
    {
        foreach (string ext in new[] { ".mp3", ".wav", ".m4a", ".wma", ".aac" })
        {
            string candidate = Path.Combine(_soundsDir, baseName + ext);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private void RegisterAllHotkeys()
    {
        UnregisterAllHotkeys();
        foreach (var entry in _entries)
        {
            if (TryParseHotkey(entry.Key, out uint mods, out uint vk))
            {
                int id = _nextHotkeyId++;
                if (RegisterHotKey(Handle, id, mods, vk))
                {
                    _hotkeyMap[id] = entry;
                }
            }
        }
    }

    private void UnregisterAllHotkeys()
    {
        foreach (int id in _hotkeyMap.Keys)
        {
            UnregisterHotKey(Handle, id);
        }
        _hotkeyMap.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            if (_hotkeyMap.TryGetValue(id, out var entry))
            {
                PlayEntry(entry);
            }
        }
        base.WndProc(ref m);
    }

    private static bool TryParseHotkey(string raw, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string normalized = raw.Trim().ToUpperInvariant();
        if (normalized.StartsWith("KEY_") && normalized.Length == 5)
            normalized = normalized[4..];

        string[] parts = normalized.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string keyToken = parts[^1];

        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                case "WIN":
                    modifiers |= MOD_WIN;
                    break;
            }
        }

        vk = keyToken switch
        {
            "NUMPAD0" => 0x60,
            "NUMPAD1" => 0x61,
            "NUMPAD2" => 0x62,
            "NUMPAD3" => 0x63,
            "NUMPAD4" => 0x64,
            "NUMPAD5" => 0x65,
            "NUMPAD6" => 0x66,
            "NUMPAD7" => 0x67,
            "NUMPAD8" => 0x68,
            "NUMPAD9" => 0x69,
            "ADD" => 0x6B,
            "SUBTRACT" => 0x6D,
            "DECIMAL" => 0x6E,
            "OEM_PLUS" => 0xBB,
            "OEM_MINUS" => 0xBD,
            "OEM_6" => 0xDD,
            "INSERT" => 0x2D,
            "DELETE" => 0x2E,
            "F1" => 0x70, "F2" => 0x71, "F3" => 0x72, "F4" => 0x73,
            "F5" => 0x74, "F6" => 0x75, "F7" => 0x76, "F8" => 0x77,
            "F9" => 0x78, "F10" => 0x79, "F11" => 0x7A, "F12" => 0x7B,
            _ when keyToken.Length == 1 && char.IsLetterOrDigit(keyToken[0]) => (uint)keyToken[0],
            _ => 0
        };

        return vk != 0;
    }

    private void OpenSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.BringToFront();
            _settingsForm.Focus();
            return;
        }

        _settingsForm = new SettingsForm(
            _devices,
            _overlapSounds,
            _firstDevice,
            _secondDevice,
            _firstVolume,
            _secondVolume,
            _soundsDir,
            _iniPath,
            (overlap, dev1, dev2, vol1, vol2) =>
            {
                _overlapSounds = overlap;
                _firstDevice = dev1;
                _secondDevice = dev2;
                _firstVolume = vol1;
                _secondVolume = vol2;
                ApplyVolumesToClips();
                SaveSettings();
            });
        _settingsForm.Show(this);
    }

    private List<string> GetOutputDevices()
    {
        var list = new List<string>();
        uint count = waveOutGetNumDevs();
        uint size = (uint)Marshal.SizeOf<WAVEOUTCAPS>();
        for (uint i = 0; i < count; i++)
        {
            var caps = new WAVEOUTCAPS();
            if (waveOutGetDevCaps((IntPtr)i, ref caps, size) == 0 && !string.IsNullOrWhiteSpace(caps.szPname))
            {
                list.Add(caps.szPname);
            }
        }
        return list;
    }

    private void LoadSettings()
    {
        var map = ReadIniSection("Sound");
        _overlapSounds = map.TryGetValue("Overlap", out var ov) ? ov == "1" : true;
        _firstDevice = map.TryGetValue("FirstDevice", out var d1) && !string.IsNullOrWhiteSpace(d1)
            ? d1
            : (_devices.FirstOrDefault(x => x.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)) ?? _devices[0]);
        _secondDevice = map.TryGetValue("SecondDevice", out var d2) && !string.IsNullOrWhiteSpace(d2)
            ? d2
            : (_devices.FirstOrDefault(x => x.Contains("Speakers", StringComparison.OrdinalIgnoreCase)) ?? _devices[0]);
        _firstVolume = map.TryGetValue("FirstVolume", out var v1) && int.TryParse(v1, out int iv1) ? Math.Clamp(iv1, 0, 100) : 100;
        _secondVolume = map.TryGetValue("SecondVolume", out var v2) && int.TryParse(v2, out int iv2) ? Math.Clamp(iv2, 0, 100) : 100;
        _masterVolume = map.TryGetValue("MasterVolume", out var vm) && int.TryParse(vm, out int ivm) ? Math.Clamp(ivm, 0, 100) : 100;
    }

    private void SaveSettings()
    {
        var lines = new List<string>
        {
            "[Sound]",
            $"Overlap={(_overlapSounds ? 1 : 0)}",
            $"FirstDevice={_firstDevice}",
            $"SecondDevice={_secondDevice}",
            $"FirstVolume={_firstVolume}",
            $"SecondVolume={_secondVolume}",
            $"MasterVolume={_masterVolume}",
            "",
            "[Entries]",
            $"Count={_entries.Count}"
        };

        for (int i = 0; i < _entries.Count; i++)
        {
            lines.Add($"Name_{i + 1}={_entries[i].Name}");
            lines.Add($"Key_{i + 1}={_entries[i].Key}");
            lines.Add($"File_{i + 1}={_entries[i].FilePath}");
        }

        File.WriteAllLines(_iniPath, lines, Encoding.UTF8);
    }

    private void LoadOrSeedEntries()
    {
        var sec = ReadIniSection("Entries");
        if (sec.TryGetValue("Count", out var cStr) && int.TryParse(cStr, out int count) && count > 0)
        {
            for (int i = 1; i <= count; i++)
            {
                string name = sec.GetValueOrDefault($"Name_{i}", "");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _entries.Add(new SoundEntry
                    {
                        Name = name,
                        Key = sec.GetValueOrDefault($"Key_{i}", ""),
                        FilePath = sec.GetValueOrDefault($"File_{i}", "")
                    });
                }
            }
            return;
        }

        var defaults = new (string Name, string Key)[]
        {
            ("quack", "NUMPAD9"),
            ("loud quack", "NUMPAD8"),
            ("multiple quacks", "NUMPAD7"),
            ("duck laugh", "NUMPAD6"),
            ("angry duck", "NUMPAD5"),
            ("duck scream", "NUMPAD4"),
            ("duck sniff", "NUMPAD3"),
            ("duck vomit", "NUMPAD2"),
            ("duck fart", "NUMPAD1"),
            ("duck bite", "NUMPAD0"),
            ("duck walk", "DECIMAL"),
            ("duck kiss", "SUBTRACT"),
            ("cat call", "ADD"),
            ("vine boom", "OEM_PLUS"),
            ("cry", "OEM_MINUS"),
            ("duck rizz song", "KEY_0"),
            ("sad song", "KEY_9"),
            ("slap", "KEY_8"),
            ("sus clap", "KEY_7"),
            ("suspicious (james doaks)", "KEY_6"),
            ("slurp", "KEY_5"),
            ("firewood burning", "OEM_6"),
            ("dying duck", "INSERT"),
            ("ok", "DELETE")
        };

        foreach (var (n, k) in defaults)
        {
            _entries.Add(new SoundEntry
            {
                Name = n,
                Key = k,
                FilePath = ResolveSoundFile(n) ?? ""
            });
        }

        if (Directory.Exists(_soundsDir))
        {
            foreach (string file in Directory.GetFiles(_soundsDir))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".mp3" or ".wav" or ".m4a" or ".wma" or ".aac")
                {
                    string baseName = Path.GetFileNameWithoutExtension(file);
                    var existing = _entries.FirstOrDefault(e => string.Equals(e.Name, baseName, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null)
                    {
                        if (string.IsNullOrWhiteSpace(existing.FilePath))
                            existing.FilePath = file;
                    }
                    else
                    {
                        _entries.Add(new SoundEntry { Name = baseName, Key = "", FilePath = file });
                    }
                }
            }
        }

        SaveEntries();
    }

    private void SaveEntries() => SaveSettings();

    private Dictionary<string, string> ReadIniSection(string sectionName)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_iniPath))
            return result;

        string currentSection = "";
        foreach (string rawLine in File.ReadAllLines(_iniPath, Encoding.UTF8))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                continue;
            }
            if (!string.Equals(currentSection, sectionName, StringComparison.OrdinalIgnoreCase))
                continue;

            int eq = line.IndexOf('=');
            if (eq > 0)
            {
                string k = line[..eq].Trim();
                string v = line[(eq + 1)..].Trim();
                result[k] = v;
            }
        }
        return result;
    }

    private static string? PromptText(string title, string prompt, string defaultValue)
    {
        using var form = new Form
        {
            Text = title,
            ClientSize = new Size(300, 120),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = new Font("Segoe UI", 9F)
        };
        var lbl = new Label { Text = prompt, Location = new Point(12, 12), Size = new Size(276, 20) };
        var tb = new TextBox { Text = defaultValue, Location = new Point(12, 36), Size = new Size(276, 24) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(128, 74), Size = new Size(75, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(213, 74), Size = new Size(75, 28) };
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        form.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
        return form.ShowDialog() == DialogResult.OK ? tb.Text : null;
    }
}

public sealed class SettingsForm : Form
{
    public SettingsForm(
        List<string> devices,
        bool overlap,
        string firstDev,
        string secondDev,
        int firstVol,
        int secondVol,
        string soundsDir,
        string iniPath,
        Action<bool, string, string, int, int> onChanged)
    {
        Text = "Settings";
        Font = new Font("Segoe UI", 9F);
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ClientSize = new Size(380, 255);
        TopMost = true;

        var tabs = new TabControl { Location = new Point(8, 8), Size = new Size(364, 238) };
        var tabKeyboard = new TabPage("Keyboard");
        var tabSound = new TabPage("Sound");
        var tabPresets = new TabPage("Presets");
        var tabOther = new TabPage("Other");

        tabKeyboard.Controls.Add(new Label
        {
            Text = "Right-click any row in Sounds to assign or edit its hotkey.",
            Location = new Point(14, 16),
            Size = new Size(320, 40)
        });

        var overlapBox = new GroupBox { Text = "Overlap", Location = new Point(12, 10), Size = new Size(330, 54) };
        var overlapChk = new CheckBox { Text = "Overlap sounds", Checked = overlap, Location = new Point(14, 22), AutoSize = true };
        overlapBox.Controls.Add(overlapChk);

        var outBox = new GroupBox { Text = "Output Devices", Location = new Point(12, 72), Size = new Size(330, 126) };
        var lblFirst = new Label { Text = "First:", Location = new Point(12, 24), Size = new Size(46, 20) };
        var ddlFirst = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(64, 20), Size = new Size(254, 24) };
        ddlFirst.Items.AddRange(devices.Cast<object>().ToArray());
        ddlFirst.SelectedItem = devices.Contains(firstDev) ? firstDev : devices[0];

        var sldFirst = new TrackBar { Minimum = 0, Maximum = 100, Value = firstVol, TickFrequency = 10, AutoSize = false, Location = new Point(36, 46), Size = new Size(282, 20) };

        var lblSecond = new Label { Text = "Second:", Location = new Point(12, 74), Size = new Size(46, 20) };
        var ddlSecond = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(64, 70), Size = new Size(254, 24) };
        ddlSecond.Items.AddRange(devices.Cast<object>().ToArray());
        ddlSecond.SelectedItem = devices.Contains(secondDev) ? secondDev : devices[0];

        var sldSecond = new TrackBar { Minimum = 0, Maximum = 100, Value = secondVol, TickFrequency = 10, AutoSize = false, Location = new Point(36, 96), Size = new Size(282, 20) };

        outBox.Controls.AddRange(new Control[] { lblFirst, ddlFirst, sldFirst, lblSecond, ddlSecond, sldSecond });
        tabSound.Controls.AddRange(new Control[] { overlapBox, outBox });

        var dirBox = new TextBox { Text = soundsDir, ReadOnly = true, Location = new Point(14, 38), Size = new Size(326, 24) };
        var openFolderBtn = new Button { Text = "Open Sounds Folder", Location = new Point(14, 72), Size = new Size(130, 28) };
        openFolderBtn.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", soundsDir);
        tabPresets.Controls.AddRange(new Control[]
        {
            new Label { Text = "Sounds folder:", Location = new Point(14, 16), Size = new Size(200, 18) },
            dirBox, openFolderBtn
        });

        var iniBox = new TextBox { Text = iniPath, ReadOnly = true, Location = new Point(14, 38), Size = new Size(326, 24) };
        tabOther.Controls.AddRange(new Control[]
        {
            new Label { Text = "Config file:", Location = new Point(14, 16), Size = new Size(200, 18) },
            iniBox
        });

        tabs.TabPages.AddRange(new[] { tabKeyboard, tabSound, tabPresets, tabOther });
        tabs.SelectedTab = tabSound;
        Controls.Add(tabs);

        void NotifyChange() => onChanged(
            overlapChk.Checked,
            ddlFirst.SelectedItem?.ToString() ?? devices[0],
            ddlSecond.SelectedItem?.ToString() ?? devices[0],
            sldFirst.Value,
            sldSecond.Value);

        overlapChk.CheckedChanged += (_, _) => NotifyChange();
        ddlFirst.SelectedIndexChanged += (_, _) => NotifyChange();
        ddlSecond.SelectedIndexChanged += (_, _) => NotifyChange();
        sldFirst.ValueChanged += (_, _) => NotifyChange();
        sldSecond.ValueChanged += (_, _) => NotifyChange();
    }
}
