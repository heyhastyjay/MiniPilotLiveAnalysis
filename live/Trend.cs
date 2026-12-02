using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

public static class Trend {
  static readonly DateTime Epoch = new DateTime(1970, 1, 1);
  const long EstOffset = 5 * 3600;

  // SpecView and Cole-Parmer stamps are lab wall clock. The run is the local
  // calendar day. Files from an earlier day stay in the folder and are skipped.
  static long WallSeconds(DateTime wall) {
    var plain = new DateTime(wall.Year, wall.Month, wall.Day, wall.Hour, wall.Minute, wall.Second);
    return (long)(plain - Epoch).TotalSeconds;
  }

  static long RunFloor() {
    // The sample folder is one stored run. Do not clip it to today.
    if (showingSample) return 0;
    return WallSeconds(DateTime.Today);
  }

  static bool InRun(long t) {
    return t >= RunFloor();
  }

  static string EmptyTrend() {
    string day = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var sb = new StringBuilder();
    sb.Append("{\"start\":\"").Append(day).Append("T00:00:00\",\"updated\":\"").Append(day).Append("T00:00:00\",\"samples\":0,\"coleSamples\":0");
    if (showingSample) sb.Append(",\"sample\":true");
    if (forcePrevious) sb.Append(",\"previous\":true");
    sb.Append(",\"times\":[0],\"injections\":[],\"series\":[]}");
    return sb.ToString();
  }

  static string LabRoot() {
    string env = Environment.GetEnvironmentVariable("LABDROP");
    if (!string.IsNullOrEmpty(env)) return env;
    return @"C:\LabDrop";
  }

  static string specViewDir;
  static string coleDir;
  static string gcDir;
  static string sampleSpecViewDir;
  static string sampleColeDir;
  static string sampleGcDir;
  static bool showingSample;
  static bool forcePrevious;

  public static void UseLocations(string specView, string cole, string gc) {
    specViewDir = specView;
    coleDir = cole;
    gcDir = gc;
  }

  public static void UseSample(string specView, string cole, string gc) {
    sampleSpecViewDir = specView;
    sampleColeDir = cole;
    sampleGcDir = gc;
  }

  // A loaded previous run replaces the live folders until it is cleared.
  public static void UsePrevious(bool force, string specView, string cole, string gc) {
    forcePrevious = force;
    sampleSpecViewDir = specView ?? "";
    sampleColeDir = cole ?? "";
    sampleGcDir = gc ?? "";
  }

  // Today's folders win. A missing folder or an empty day falls back to the
  // stored run: Data/ from the downloaded results zip, or sample/ if that is empty.
  // Load previous run forces that stored run even when today has live files.
  static void SelectFeed() {
    if (forcePrevious) {
      showingSample = true;
      return;
    }
    showingSample = false;
    if (ReadAllSpecViewLogs(SpecViewDir(), true).Count > 0) return;
    if (SamplesFromLiveTail(Path.Combine(SpecViewDir(), "livelog.csv")).Count > 0) return;
    if (string.IsNullOrEmpty(sampleSpecViewDir)) return;
    showingSample = true;
    if (ReadAllSpecViewLogs(SpecViewDir(), true).Count == 0
        && SamplesFromLiveTail(Path.Combine(SpecViewDir(), "livelog.csv")).Count == 0)
      showingSample = false;
  }

  static string SpecViewDir() {
    if (showingSample && !string.IsNullOrEmpty(sampleSpecViewDir)) return sampleSpecViewDir;
    if (showingSample && forcePrevious) return "";
    if (!string.IsNullOrEmpty(specViewDir)) return specViewDir;
    return Path.Combine(LabRoot(), "SpecViewShareddata", "CopyLogsSpecViewData");
  }
  static string ColeDir() {
    if (showingSample && !string.IsNullOrEmpty(sampleColeDir)) return sampleColeDir;
    if (showingSample && forcePrevious) return "";
    if (!string.IsNullOrEmpty(coleDir)) return coleDir;
    return Path.Combine(LabRoot(), "ColePalmerSharedData");
  }
  static string GcDir() {
    if (showingSample && !string.IsNullOrEmpty(sampleGcDir)) return sampleGcDir;
    if (showingSample && forcePrevious) return "";
    if (!string.IsNullOrEmpty(gcDir)) return gcDir;
    return Path.Combine(LabRoot(), "TotalChromSharedData", "CopyLogsToSharedLabDrop");
  }

  static uint U32(byte[] d, int p) {
    return (uint)(d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24));
  }
  static int Valid(byte[] d, int pos) {
    if (pos + 4 > d.Length) return 0;
    byte tag = d[pos];
    if (tag != 0x03 && tag != 0x06 && tag != 0x09) return 0;
    int length = d[pos + 2] | (d[pos + 3] << 8);
    if (length < 6 || pos + length > d.Length) return 0;
    return length;
  }
  static bool BlockHeader(byte[] d, int pos) {
    if (pos + 8 > d.Length || d[pos] != 0x01 || d[pos + 2] != 0x08 || d[pos + 3] != 0x00) return false;
    uint ts = U32(d, pos + 4);
    return ts >= 946684800 && ts <= 4102444800;
  }
  static byte[] ReadShare(string path) {
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
      byte[] b = new byte[fs.Length];
      int o = 0;
      while (o < b.Length) {
        int n = fs.Read(b, o, b.Length - o);
        if (n == 0) break;
        o += n;
      }
      if (o != b.Length) {
        byte[] c = new byte[o];
        Buffer.BlockCopy(b, 0, c, 0, o);
        return c;
      }
      return b;
    }
  }

  class Series {
    public string Name;
    public string Group;
    public string Unit;
    public bool Dashed;
    public List<double?> Y = new List<double?>();
  }

  class Rst {
    public byte[] data;
    public int i;
    public byte[] Need(int n) {
      if (i + n > data.Length) throw new Exception("end");
      byte[] c = new byte[n];
      Buffer.BlockCopy(data, i, c, 0, n);
      i += n;
      return c;
    }
    public uint U32b() {
      var b = Need(4);
      return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);
    }
    public int I32b() {
      var b = Need(4);
      return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
    }
    public double F64() {
      return Trend.F64(Need(8));
    }
    public string Str() {
      uint length = U32b();
      if (length > 1000000) throw new Exception("strlen");
      int padded = (int)length + (int)((4 - length % 4) % 4);
      byte[] raw = Need(padded);
      int cut = 0;
      while (cut < length && raw[cut] != 0) cut++;
      return Encoding.GetEncoding(28591).GetString(raw, 0, cut).Trim();
    }
    public uint Ts() { uint s = U32b(); Need(8); return s; }
  }

  static double? BeDouble(byte[] d, int p) {
    if (p < 0 || p + 8 > d.Length) return null;
    byte[] rev = new byte[8];
    for (int k = 0; k < 8; k++) rev[k] = d[p + 7 - k];
    double v = BitConverter.ToDouble(rev, 0);
    if (double.IsNaN(v) || double.IsInfinity(v)) return null;
    return v;
  }

  class Peak {
    public string Name;
    public double Rt;
    public double Area;
    public double Height;
    public double Pct;
  }

  static double F64(byte[] raw) {
    // Each 32-bit half is stored byte-swapped. Reading those bytes as a
    // little-endian double is the peak-table number.
    byte[] ordered = new byte[] { raw[3], raw[2], raw[1], raw[0], raw[7], raw[6], raw[5], raw[4] };
    return BitConverter.ToDouble(ordered, 0);
  }

  static Peak ReadPeak(Rst r) {
    for (int k = 0; k < 6; k++) r.I32b();
    r.F64();
    double retentionS = r.F64();
    r.F64();
    double area = r.F64();
    double height = r.F64();
    for (int k = 0; k < 9; k++) r.U32b();
    r.F64();
    r.F64();
    string component = r.Str();
    r.I32b();
    r.I32b();
    r.I32b();
    r.F64();
    double fraction = r.F64();
    for (int k = 0; k < 4; k++) r.F64();
    r.U32b();
    r.U32b();
    r.F64();
    r.Need(40);
    return new Peak { Name = component, Rt = retentionS / 60.0, Area = area, Height = height, Pct = fraction * 100.0 };
  }

  static bool Plausible(Peak peak) {
    if (double.IsNaN(peak.Rt) || double.IsInfinity(peak.Rt)) return false;
    if (double.IsNaN(peak.Area) || double.IsInfinity(peak.Area)) return false;
    if (double.IsNaN(peak.Height) || double.IsInfinity(peak.Height)) return false;
    if (peak.Rt <= 0 || peak.Rt > 180) return false;
    return peak.Pct >= -1.0 && peak.Pct <= 110.0;
  }

  static bool AreasMatch(double total, double got) {
    double tol = Math.Max(1e-4, Math.Abs(total) * 1e-8);
    return Math.Abs(got - total) <= tol;
  }

  static void SkipGroups(Rst r) {
    r.Need(4);
    uint count = r.U32b();
    if (count > 10000) throw new Exception("groups");
    for (int i = 0; i < count; i++) {
      r.Str();
      r.U32b();
      r.U32b();
      for (int k = 0; k < 5; k++) r.F64();
      for (int k = 0; k < 3; k++) r.U32b();
      for (int k = 0; k < 5; k++) r.F64();
      for (int k = 0; k < 3; k++) r.U32b();
    }
  }

  static List<Peak> ScanPeaks(byte[] data, double totalArea) {
    List<Peak> best = null;
    double bestDiff = 1e300;
    for (int pos = 0; pos + 4 <= data.Length; pos += 4) {
      if (data[pos] != 0) continue;
      var trial = new Rst();
      trial.data = data;
      trial.i = pos;
      try {
        uint count = trial.U32b();
        if (count == 0 || count > 100) continue;
        var peaks = new List<Peak>();
        double sum = 0;
        for (int i = 0; i < count; i++) {
          Peak peak = ReadPeak(trial);
          if (!Plausible(peak)) throw new Exception("skip");
          peaks.Add(peak);
          sum += peak.Area;
        }
        if (!AreasMatch(totalArea, sum)) continue;
        double diff = Math.Abs(sum - totalArea);
        if (diff < bestDiff) { best = peaks; bestDiff = diff; }
      } catch { }
    }
    if (best == null) throw new Exception("no peak table");
    best.Sort((a, b) => a.Rt.CompareTo(b.Rt));
    return best;
  }

  static List<Peak> ReadPeaks(byte[] data) {
    var r = new Rst();
    r.data = data;
    r.i = 0;
    var mag = r.Need(4);
    if (mag[0] != (byte)'P') throw new Exception("not rst");
    for (int k = 0; k < 6; k++) r.U32b();
    r.Str(); r.Str(); r.Str(); r.Str();
    r.Ts();
    r.Str(); r.Str();
    r.Ts();
    r.Str();
    r.U32b(); r.U32b();
    r.Str(); r.Str();
    double total = r.F64();
    r.F64(); r.F64(); r.F64();
    r.U32b();
    r.Str(); r.Str();
    r.U32b();
    r.Ts();
    r.U32b();
    r.Str(); r.Str();
    r.I32b();
    r.Str();
    r.U32b(); r.U32b();
    r.F64();
    r.U32b(); r.U32b();
    r.Str();
    r.F64(); r.F64();
    r.U32b();
    r.Need(8);
    r.Str();
    r.I32b(); r.I32b(); r.I32b();
    r.Str(); r.Str(); r.Str();
    for (int k = 0; k < 10; k++) r.Str();
    for (int k = 0; k < 8; k++) r.F64();
    r.I32b();
    r.Str();
    r.I32b();
    r.Str(); r.Str();
    r.I32b();
    r.Str(); r.Str(); r.Str();
    r.Need(44);
    int mark = r.i;
    try {
      SkipGroups(r);
      uint count = r.U32b();
      if (count <= 10000) {
        var found = new List<Peak>();
        double sum = 0;
        for (int i = 0; i < count; i++) {
          Peak peak = ReadPeak(r);
          if (!Plausible(peak)) throw new Exception("peak");
          found.Add(peak);
          sum += peak.Area;
        }
        if (count == 0 || AreasMatch(total, sum)) {
          found.Sort((a, b) => a.Rt.CompareTo(b.Rt));
          return found;
        }
      }
    } catch { r.i = mark; }
    return ScanPeaks(data, total);
  }

  static void ComponentAreas(byte[] data, out double? h2, out double? co, out double? co2, out double? ch4) {
    h2 = null; co = null; co2 = null; ch4 = null;
    List<Peak> peaks = ReadPeaks(data);
    foreach (Peak peak in peaks) {
      string name = peak.Name ?? "";
      if (name.Length == 0 && peak.Rt >= 0.7 && peak.Rt <= 1.1 && peak.Area > 1000000) name = "Hydrogen";
      if (name == "Hydrogen") { if (!h2.HasValue || peak.Area > h2.Value) h2 = peak.Area; }
      else if (name == "Carbon Monoxide") { if (!co.HasValue || peak.Area > co.Value) co = peak.Area; }
      else if (name == "Carbon Dioxide") { if (!co2.HasValue || peak.Area > co2.Value) co2 = peak.Area; }
      else if (name == "Methane") { if (!ch4.HasValue || peak.Area > ch4.Value) ch4 = peak.Area; }
    }
  }

  static double? PeakArea(byte[] data, string name) {
    byte[] pat = Encoding.ASCII.GetBytes(name);
    for (int i = 0; i + pat.Length + 88 <= data.Length; i++) {
      bool ok = true;
      for (int j = 0; j < pat.Length; j++) if (data[i + j] != pat[j]) { ok = false; break; }
      if (!ok) continue;
      int pad = (4 - (pat.Length % 4)) % 4;
      double? area = BeDouble(data, i + pat.Length + pad + 80);
      if (!area.HasValue || area.Value < 100 || area.Value > 1e9) return null;
      return area;
    }
    return null;
  }

  static uint Acquired(byte[] data) {
    var r = new Rst();
    r.data = data;
    r.i = 0;
    var mag = r.Need(4);
    if (mag[0] != (byte)'P') throw new Exception("not rst");
    for (int k = 0; k < 6; k++) r.U32b();
    r.Str(); r.Str(); r.Str(); r.Str();
    r.Ts();
    r.Str(); r.Str();
    r.Ts();
    r.Str();
    r.U32b(); r.U32b();
    r.Str(); r.Str();
    r.Need(8); r.Need(8); r.Need(8); r.Need(8);
    r.U32b();
    r.Str(); r.Str();
    r.U32b();
    return r.Ts();
  }

  static int RunNo(string name) {
    int us = name.IndexOf('_');
    if (us < 0) return 0;
    int end = us + 1;
    while (end < name.Length && char.IsDigit(name[end])) end++;
    int n;
    return int.TryParse(name.Substring(us + 1, end - us - 1), out n) ? n : 0;
  }

  static string Friendly(string name) {
    switch (name) {
      case "Loop1.Process Value": return "Reactor";
      case "Loop1.Working SetPoint": return "Reactor setpoint";
      case "Loop1.Output": return "Reactor output";
      case "Loop2.Process Value": return "Loop 2 temperature";
      case "Loop2.Working SetPoint": return "Loop 2 setpoint";
      case "Loop2.Output": return "Loop 2 output";
      case "Loop3.Process Value": return "Loop 3 temperature";
      case "Loop3.Working SetPoint": return "Loop 3 setpoint";
      case "Loop3.Output": return "Loop 3 output";
      case "Loop4.Process Value": return "reactor pressure";
      case "Loop4.Working SetPoint": return "Pressure setpoint";
      case "Loop4.Output": return "Pressure output";
      case "Loop6.Process Value": return "Loop 6 temperature";
      case "Tags500-.Tag 15": return "Tag 15";
      case "Tags500-.Tag 14": return "Tag 14";
      case "Tags500-.Tag 11": return "Tag 11";
      case "Tags500-.Tag 16": return "Tag 16";
      case "AIs-.Module5 Inp1": return "Inlet Brooks H2";
      case "Variables-.Variable 35": return "Inlet Brooks H2 setpoint";
      case "AIs-.Module5 Inp2": return "Inlet Brooks N2";
      case "Variables-.Variable 41": return "Inlet Brooks N2 setpoint";
      case "AIs-.Module5 Inp3": return "Pressure feedback";
      case "AIs-.Module5 Inp4": return "Module 5 input 4";
      case "AIs-.Module5 Inp5": return "Module 5 input 5";
      case "AIs-.Module5 Inp6": return "Module 5 input 6";
      case "AIs-.Module5 Inp7": return "Module 5 input 7";
      case "AIs-.Module5 Inp8": return "Module 5 input 8";
      case "AIs-.Module4 Inp3": return "Module 4 input 3";
      default: return name;
    }
  }

  static void Classify(Series s) {
    string n = s.Name;
    s.Dashed = n.IndexOf("setpoint", StringComparison.OrdinalIgnoreCase) >= 0;
    if (n.IndexOf("setpoint", StringComparison.OrdinalIgnoreCase) >= 0) {
      if (n.IndexOf("Inlet", StringComparison.OrdinalIgnoreCase) >= 0) { s.Group = "inlet"; s.Unit = "SCCM"; }
      else if (n.IndexOf("ressure", StringComparison.OrdinalIgnoreCase) >= 0) { s.Group = "pressure"; s.Unit = ""; }
      else { s.Group = "temp"; s.Unit = "°C"; }
      return;
    }
    if (n.IndexOf("output", StringComparison.OrdinalIgnoreCase) >= 0) {
      s.Group = "output"; s.Unit = "%"; return;
    }
    if (n.StartsWith("Module 5 input", StringComparison.Ordinal)) {
      s.Group = "temp"; s.Unit = "°C"; return;
    }
    if (n.Equals("Reactor", StringComparison.OrdinalIgnoreCase)) {
      s.Group = "temp"; s.Unit = "°C"; return;
    }
    if (n.IndexOf("Inlet", StringComparison.OrdinalIgnoreCase) >= 0) {
      s.Group = "inlet"; s.Unit = "SCCM"; return;
    }
    if (n.IndexOf("ColePalmer Mass Flow", StringComparison.OrdinalIgnoreCase) >= 0) {
      s.Group = "flow"; s.Unit = "SLPM"; return;
    }
    if (n.IndexOf("Outlet meter pressure", StringComparison.OrdinalIgnoreCase) >= 0) {
      s.Group = "meter"; s.Unit = "psia"; return;
    }
    if (n.IndexOf("Outlet meter temperature", StringComparison.OrdinalIgnoreCase) >= 0 ||
        n.IndexOf("temperature", StringComparison.OrdinalIgnoreCase) >= 0 ||
        n.StartsWith("Tag 15") || n.StartsWith("Tag 14") || n.StartsWith("Tag 11")) {
      s.Group = "temp"; s.Unit = "°C"; return;
    }
    if (n.IndexOf("ressure", StringComparison.OrdinalIgnoreCase) >= 0) {
      s.Group = "pressure"; s.Unit = ""; return;
    }
    s.Group = "other"; s.Unit = "";
  }

  static bool Same(List<double?> a, List<double?> b) {
    if (a.Count != b.Count) return false;
    for (int i = 0; i < a.Count; i++) {
      if (a[i].HasValue != b[i].HasValue) return false;
      if (a[i].HasValue && Math.Abs(a[i].Value - b[i].Value) > 1.0) return false;
    }
    return true;
  }

  static double? Clean(string name, float value) {
    if (float.IsNaN(value) || float.IsInfinity(value)) return null;
    if ((name == "AIs-.Module5 Inp1" || name == "AIs-.Module5 Inp2") && (value < -20 || value > 5000)) return null;
    return value;
  }

  class SvSample {
    public long T;
    public int Ord;
    public Dictionary<string, double?> Values = new Dictionary<string, double?>();
  }

  static List<string> SpecViewLogs(string dir) {
    var files = new List<string>();
    if (!Directory.Exists(dir)) return files;
    foreach (string f in Directory.GetFiles(dir)) {
      // Run names change. Match *.LOG, never one file name.
      if (Path.GetExtension(f).Equals(".LOG", StringComparison.OrdinalIgnoreCase)) files.Add(f);
    }
    files.Sort(StringComparer.OrdinalIgnoreCase);
    return files;
  }

  static List<SvSample> ReadSpecViewLog(byte[] data, bool clean, int ordBase) {
    var samples = new List<SvSample>();
    int pos = 0;
    while (pos + 8 <= data.Length && !(data[pos] == 0x09 && Valid(data, pos) > 0)) pos++;
    var idName = new Dictionary<uint, string>();
    while (pos + 8 <= data.Length && !BlockHeader(data, pos)) {
      int length = Valid(data, pos);
      if (length == 0) { pos++; continue; }
      if (data[pos] == 0x09 && length >= 13) {
        uint ident = U32(data, pos + 4);
        string name = Encoding.GetEncoding(28591).GetString(data, pos + 12, length - 12).Split('\0')[0].Trim(' ', ';');
        if (name.Length > 0 && !idName.ContainsKey(ident)) idName[ident] = name;
      }
      pos += length;
    }
    while (pos + 8 <= data.Length && BlockHeader(data, pos)) {
      uint ts = U32(data, pos + 4);
      pos += 8;
      if (pos + 4 <= data.Length && data[pos] == 0x08 && data[pos + 1] == 0x00 && data[pos + 2] == 0x04 && data[pos + 3] == 0x00) pos += 4;
      var sample = new SvSample();
      sample.T = ts;
      sample.Ord = ordBase + samples.Count;
      while (pos < data.Length && !BlockHeader(data, pos)) {
        int length = Valid(data, pos);
        if (length == 0) { pos = data.Length; break; }
        if (data[pos] == 0x03 && length >= 12) {
          uint ident = U32(data, pos + 4);
          string name;
          if (idName.TryGetValue(ident, out name)) {
            float raw = BitConverter.ToSingle(data, pos + 8);
            if (float.IsNaN(raw) || float.IsInfinity(raw)) sample.Values[name] = null;
            else sample.Values[name] = clean ? Clean(name, raw) : (double)raw;
          }
        }
        pos += length;
      }
      samples.Add(sample);
    }
    return samples;
  }

  static List<SvSample> ReadAllSpecViewLogs(string dir, bool clean) {
    var all = new List<SvSample>();
    int ord = 0;
    long floor = RunFloor();
    foreach (string f in SpecViewLogs(dir)) {
      try {
        var part = ReadSpecViewLog(ReadShare(f), clean, ord);
        part.RemoveAll(s => s.T < floor);
        ord += part.Count + 1;
        if (part.Count > 0) all.AddRange(part);
      } catch { }
    }
    all.Sort((a, b) => {
      int c = a.T.CompareTo(b.T);
      return c != 0 ? c : a.Ord.CompareTo(b.Ord);
    });
    return all;
  }

  class TimedValues {
    public long T;
    public Dictionary<string, double> Values = new Dictionary<string, double>();
  }

  class ColePoint {
    public long T;
    public double P, C, V, M;
  }

  // Names change every run. Match the prefix and extension, never one date.
  static List<string> FilesByPrefix(string dir, string prefix, string extension) {
    var files = new List<string>();
    if (!Directory.Exists(dir)) return files;
    foreach (string f in Directory.GetFiles(dir)) {
      string name = Path.GetFileName(f);
      if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
          && Path.GetExtension(name).Equals(extension, StringComparison.OrdinalIgnoreCase))
        files.Add(f);
    }
    files.Sort(StringComparer.OrdinalIgnoreCase);
    return files;
  }

  // "PuTTY log 2026.11.21 12:40:24" — the numbers come from the file.
  static bool TryLogClock(string line, out DateTime t0) {
    t0 = default(DateTime);
    if (line == null || !line.StartsWith("=~", StringComparison.Ordinal)) return false;
    int mark = line.IndexOf("log ", StringComparison.Ordinal);
    if (mark < 0) return false;
    string[] bits = line.Substring(mark + 4).Split(new[] { ' ', '.', ':', '=' }, StringSplitOptions.RemoveEmptyEntries);
    if (bits.Length < 6) return false;
    int y, mo, d, h, mi, s;
    if (!int.TryParse(bits[0], out y) || !int.TryParse(bits[1], out mo) || !int.TryParse(bits[2], out d)
        || !int.TryParse(bits[3], out h) || !int.TryParse(bits[4], out mi) || !int.TryParse(bits[5], out s)) return false;
    try { t0 = new DateTime(y, mo, d, h, mi, s); }
    catch (ArgumentOutOfRangeException) { return false; }
    return true;
  }

  static void ReadColeLogs(string folder, List<long> t, List<double> p, List<double> c, List<double> v, List<double> m) {
    var pts = new List<ColePoint>();
    foreach (string f in FilesByPrefix(folder, "flowlog-", ".log")) {
      string text;
      try {
        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs, Encoding.ASCII)) text = sr.ReadToEnd();
      } catch { continue; }
      DateTime? t0 = null;
      int seq = 0;
      foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
        DateTime clock;
        if (TryLogClock(line, out clock)) { t0 = clock; seq = 0; continue; }
        if (!t0.HasValue) continue;
        string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 5) continue;
        if (!parts[parts.Length - 1].Equals("N2", StringComparison.OrdinalIgnoreCase)) continue;
        double pv, cv, vv, mv;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out pv)) continue;
        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out cv)) continue;
        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out vv)) continue;
        if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out mv)) continue;
        long sec = (long)(t0.Value - Epoch).TotalSeconds + seq;
        seq++;
        if (!InRun(sec)) continue;
        pts.Add(new ColePoint {
          T = sec,
          P = pv, C = cv, V = vv, M = mv
        });
      }
    }
    pts.Sort((a, b) => a.T.CompareTo(b.T));
    foreach (var pt in pts) {
      t.Add(pt.T); p.Add(pt.P); c.Add(pt.C); v.Add(pt.V); m.Add(pt.M);
    }
  }

  // livelog.csv lines are "Time,HH:mm:ss" with no date. The date is the last
  // *.LOG sample. A clock that jumps backwards has crossed midnight.
  static List<TimedValues> ReadLiveTail(string path, long lastTs) {
    var rows = new List<TimedValues>();
    if (!File.Exists(path)) return rows;
    // An untouched log from an earlier day keeps its original write time.
    DateTime wrote = File.GetLastWriteTime(path);
    if (!showingSample && wrote < DateTime.Today) return rows;
    DateTime day;
    long cursor;
    if (lastTs > 0) {
      day = Epoch.AddSeconds(lastTs);
      cursor = lastTs;
    } else {
      day = new DateTime(wrote.Year, wrote.Month, wrote.Day);
      cursor = long.MinValue;
    }
    TimeSpan prevClock = TimeSpan.Zero;
    bool haveClock = false;
    string text;
    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    using (var sr = new StreamReader(fs, Encoding.ASCII)) text = sr.ReadToEnd();
    foreach (string rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
      int at = rawLine.IndexOf("Time,", StringComparison.Ordinal);
      if (at < 0) continue;
      string line = at > 0 ? rawLine.Substring(at) : rawLine;
      string[] parts = line.Split(',');
      if (parts.Length < 4 || parts[0] != "Time") continue;
      DateTime clock;
      if (!DateTime.TryParseExact(parts[1], "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out clock)
          && !DateTime.TryParseExact(parts[1], "H:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out clock)) continue;
      if (haveClock && clock.TimeOfDay < prevClock) day = day.AddDays(1);
      prevClock = clock.TimeOfDay;
      haveClock = true;
      var wall = new DateTime(day.Year, day.Month, day.Day, clock.Hour, clock.Minute, clock.Second);
      long sec = (long)(wall - Epoch).TotalSeconds;
      if (sec <= cursor) continue;
      var sample = new Dictionary<string, double>();
      for (int i = 2; i + 1 < parts.Length; i += 2) {
        double dv;
        if (!double.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out dv)) continue;
        sample[parts[i]] = dv;
      }
      if (!InRun(sec)) continue;
      rows.Add(new TimedValues { T = sec, Values = sample });
      cursor = sec;
      day = wall;
    }
    if (rows.Count == 0) return rows;
    // The last line of a live file matches when it was written. A previous
    // run copied today, or still sitting in the same file, does not.
    long wroteSec = WallSeconds(wrote);
    long last = rows[rows.Count - 1].T;
    if (!showingSample && (last > wroteSec + 180 || wroteSec - last > 30 * 60)) return new List<TimedValues>();
    return rows;
  }

  static string LiveChannel(string key) {
    switch (key) {
      case "L1PV": return "Loop1.Process Value";
      case "L1SP": return "Loop1.Working SetPoint";
      case "L1Out": return "Loop1.Output";
      case "Flow1": return "AIs-.Module5 Inp2";
      case "Var41": return "Variables-.Variable 41";
      case "Flow2": return "AIs-.Module5 Inp1";
      case "Var35": return "Variables-.Variable 35";
      case "PressFB": return "AIs-.Module5 Inp3";
      case "L4PV": return "Loop4.Process Value";
      case "L4SP": return "Loop4.Working SetPoint";
      case "L4Out": return "Loop4.Output";
      default: return null;
    }
  }

  // Used when today's *.LOG has not been flushed yet and the live tail is the only file.
  static List<SvSample> SamplesFromLiveTail(string path) {
    var samples = new List<SvSample>();
    int ord = 0;
    foreach (var row in ReadLiveTail(path, 0)) {
      var sample = new SvSample();
      sample.T = row.T;
      sample.Ord = ord++;
      foreach (var kv in row.Values) {
        string name = LiveChannel(kv.Key);
        if (name == null) continue;
        sample.Values[name] = kv.Value;
      }
      if (sample.Values.Count > 0) samples.Add(sample);
    }
    return samples;
  }

  public static string BuildJson(string feedH2, string feedCo, string feedCo2, string feedCh4, string feedN2, string h2m, string h2b, string com, string cob, string co2m, string co2b, string ch4m, string ch4b) {
    SelectFeed();
    string svDir = SpecViewDir();
    string livePath = Path.Combine(svDir, "livelog.csv");
    string coleFolder = ColeDir();
    string gcFolder = GcDir();

    var samples = ReadAllSpecViewLogs(svDir, true);
    if (samples.Count == 0) samples = SamplesFromLiveTail(livePath);
    if (samples.Count == 0) return EmptyTrend();

    var times = new List<long>();
    var names = new List<string>();
    var seen = new Dictionary<string, bool>();
    foreach (var sample in samples) {
      foreach (var kv in sample.Values) {
        if (!seen.ContainsKey(kv.Key)) { seen[kv.Key] = true; names.Add(kv.Key); }
      }
    }
    var cols = new Dictionary<string, List<double?>>();
    foreach (string name in names) cols[name] = new List<double?>();
    foreach (var sample in samples) {
      times.Add(sample.T);
      foreach (string name in names) {
        double? v;
        cols[name].Add(sample.Values.TryGetValue(name, out v) ? v : null);
      }
    }

    // Drop channels that never move.
    var keep = new List<string>();
    foreach (var kv in cols) {
      double? lo = null, hi = null;
      int n = 0;
      foreach (var v in kv.Value) {
        if (!v.HasValue) continue;
        n++;
        if (!lo.HasValue || v.Value < lo.Value) lo = v.Value;
        if (!hi.HasValue || v.Value > hi.Value) hi = v.Value;
      }
      // A setpoint can sit still for the whole run. Keep it anyway.
      if (kv.Key == "Variables-.Variable 35" || kv.Key == "Variables-.Variable 41" ||
          kv.Key == "Loop1.Working SetPoint" || kv.Key == "Loop4.Working SetPoint") {
        if (n > 0) keep.Add(kv.Key);
        continue;
      }
      if (n > 10 && hi.HasValue && lo.HasValue && (hi.Value - lo.Value) > 0.2) keep.Add(kv.Key);
    }

    // Cole-Parmer / Alicat serial log, one line per second.
    var coleT = new List<long>();
    var coleP = new List<double>();
    var coleC = new List<double>();
    var coleV = new List<double>();
    var coleM = new List<double>();
    ReadColeLogs(coleFolder, coleT, coleP, coleC, coleV, coleM);

    Func<List<double>, List<double?>> sampleCole = (src) => {
      var y = new List<double?>(times.Count);
      int j = 0;
      for (int i = 0; i < times.Count; i++) {
        while (j + 1 < coleT.Count && coleT[j + 1] <= times[i]) j++;
        if (coleT.Count == 0 || coleT[j] > times[i] || times[i] - coleT[j] > 30) y.Add(null);
        else y.Add(src[j]);
      }
      return y;
    };

    var series = new List<Series>();
    foreach (string key in keep) {
      var s = new Series();
      s.Name = Friendly(key);
      s.Y = cols[key];
      Classify(s);
      if (s.Name == "Pressure feedback" || s.Name == "Loop 6 temperature" || s.Name == "Module 5 input 4" || s.Name == "Module 5 input 5" || s.Name == "Tag 16" || s.Name == "Module 4 input 3") continue;
      if (s.Group == "temp") {
        bool over = false;
        foreach (var v in s.Y) {
          if (v.HasValue && v.Value > 400) { over = true; break; }
        }
        if (over) continue;
      }
      series.Add(s);
    }
    // Live tail is applied after duplicate channels are merged.
    var liveTail = new List<KeyValuePair<long, Dictionary<string, double>>>();
    var map = new Dictionary<string, string> {
      {"L1PV", "Reactor"},
      {"L1SP", "Reactor setpoint"},
      {"L1Out", "Reactor output"},
      {"Flow1", "Inlet Brooks N2"},
      {"Var41", "Inlet Brooks N2 setpoint"},
      {"Flow2", "Inlet Brooks H2"},
      {"Var35", "Inlet Brooks H2 setpoint"},
      {"PressFB", "Pressure feedback"},
      {"L4PV", "reactor pressure"},
      {"L4SP", "Pressure setpoint"},
      {"L4Out", "Pressure output"}
    };
    foreach (var row in ReadLiveTail(livePath, times[times.Count - 1])) {
      var sample = new Dictionary<string, double>();
      foreach (var kv in row.Values) {
        string dest;
        if (!map.TryGetValue(kv.Key, out dest)) continue;
        if ((dest == "Inlet Brooks N2" || dest == "Inlet Brooks H2" || dest == "Inlet Brooks N2 setpoint" || dest == "Inlet Brooks H2 setpoint") && (kv.Value < -20 || kv.Value > 5000)) continue;
        sample[dest] = kv.Value;
      }
      liveTail.Add(new KeyValuePair<long, Dictionary<string, double>>(row.T, sample));
    }

    // Collapse channels that are the same numbers under two SpecView names.
    var merged = new List<Series>();
    var used = new bool[series.Count];
    for (int i = 0; i < series.Count; i++) {
      if (used[i]) continue;
      used[i] = true;
      string name = series[i].Name;
      for (int k = i + 1; k < series.Count; k++) {
        if (used[k]) continue;
        if (!Same(series[i].Y, series[k].Y)) continue;
        used[k] = true;
        if (name.IndexOf(series[k].Name, StringComparison.Ordinal) < 0)
          name = name + " / " + series[k].Name;
      }
      series[i].Name = name;
      merged.Add(series[i]);
    }

    // livelog can carry a setpoint before that channel is in a *.LOG file.
    foreach (string dest in new[] { "Reactor setpoint", "Pressure setpoint", "Inlet Brooks N2 setpoint", "Inlet Brooks H2 setpoint" }) {
      bool found = false;
      foreach (var ser in merged) {
        if (ser.Name == dest || ser.Name.StartsWith(dest + " /", StringComparison.Ordinal)) { found = true; break; }
      }
      if (found) continue;
      bool any = false;
      foreach (var tail in liveTail) if (tail.Value.ContainsKey(dest)) { any = true; break; }
      if (!any) continue;
      var extra = new Series();
      extra.Name = dest;
      extra.Y = new List<double?>();
      for (int i = 0; i < times.Count; i++) extra.Y.Add(null);
      Classify(extra);
      merged.Add(extra);
    }

    foreach (var tail in liveTail) {
      times.Add(tail.Key);
      foreach (var ser in merged) {
        bool hit = false;
        foreach (var kv in tail.Value) {
          if (ser.Name == kv.Key || ser.Name.StartsWith(kv.Key + " /", StringComparison.Ordinal)) {
            ser.Y.Add(kv.Value);
            hit = true;
            break;
          }
        }
        if (!hit) ser.Y.Add(null);
      }
    }
    if (coleT.Count > 0) {
      var defs = new[] {
        new Series { Name = "Outlet ColePalmer Mass Flow", Y = sampleCole(coleM) }
      };
      foreach (var s in defs) { Classify(s); merged.Add(s); }
    }

    var injections = new List<long>();
    var injNo = new List<int>();
    var injCo = new List<double?>();
    var injCo2 = new List<double?>();
    var injCh4 = new List<double?>();
    if (Directory.Exists(gcFolder)) {
      var files = new List<string>(Directory.GetFiles(gcFolder, "datafile_*.rst"));
      files.Sort((a, b) => RunNo(Path.GetFileName(a)).CompareTo(RunNo(Path.GetFileName(b))));
      foreach (string f in files) {
        try {
          byte[] rst = ReadShare(f);
          uint acq = Acquired(rst);
          long wall = (long)acq - EstOffset;
          if (!InRun(wall)) continue;
          if (wall < times[0] - 3600 || wall > times[times.Count - 1] + 3600) continue;
          injections.Add(wall);
          injNo.Add(RunNo(Path.GetFileName(f)));
          double? h2Area, coArea, co2Area, ch4Area;
          ComponentAreas(rst, out h2Area, out coArea, out co2Area, out ch4Area);
          injCo.Add(coArea);
          injCo2.Add(co2Area);
          injCh4.Add(ch4Area);
        } catch { }
      }
    }

    var knots = ReadMixKnots(gcFolder, null, null, NumText(com), NumText(cob), NumText(co2m), NumText(co2b), NumText(ch4m), NumText(ch4b));
    if (knots.Count == 0) {
      double h2 = FeedPct(feedH2), co = FeedPct(feedCo), co2 = FeedPct(feedCo2), ch4 = FeedPct(feedCh4), n2 = FeedPct(feedN2);
      if (h2 + co + co2 + ch4 + n2 > 0)
        knots.Add(new MixPoint { T = times[0], H2 = h2, Co = co, Co2 = co2, Ch4 = ch4 });
    }
    ScaleBrooks(merged, times, knots);

    long origin = times[0];
    var sb = new StringBuilder(times.Count * merged.Count * 4);
    sb.Append("{\"start\":\"").Append(Epoch.AddSeconds(origin).ToString("yyyy-MM-ddTHH:mm:ss")).Append("\"");
    sb.Append(",\"updated\":\"").Append(Epoch.AddSeconds(times[times.Count - 1]).ToString("yyyy-MM-ddTHH:mm:ss")).Append("\"");
    sb.Append(",\"samples\":").Append(times.Count);
    sb.Append(",\"coleSamples\":").Append(coleT.Count);
    if (showingSample) sb.Append(",\"sample\":true");
    if (forcePrevious) sb.Append(",\"previous\":true");
    sb.Append(",\"times\":[");
    for (int i = 0; i < times.Count; i++) {
      if (i > 0) sb.Append(',');
      sb.Append(times[i] - origin);
    }
    sb.Append("],\"injections\":[");
    for (int i = 0; i < injections.Count; i++) {
      if (i > 0) sb.Append(',');
      sb.Append("{\"n\":").Append(injNo[i]).Append(",\"t\":").Append(injections[i] - origin);
      sb.Append(",\"co\":").Append(injCo[i].HasValue ? injCo[i].Value.ToString("0", CultureInfo.InvariantCulture) : "null");
      sb.Append(",\"co2\":").Append(injCo2[i].HasValue ? injCo2[i].Value.ToString("0", CultureInfo.InvariantCulture) : "null");
      sb.Append(",\"ch4\":").Append(injCh4[i].HasValue ? injCh4[i].Value.ToString("0", CultureInfo.InvariantCulture) : "null");
      sb.Append("}");
    }
    sb.Append("],\"series\":[");
    for (int s = 0; s < merged.Count; s++) {
      if (s > 0) sb.Append(',');
      var ser = merged[s];
      sb.Append("{\"name\":\"").Append(ser.Name.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\"");
      sb.Append(",\"group\":\"").Append(ser.Group).Append("\"");
      sb.Append(",\"unit\":\"").Append(ser.Unit).Append("\"");
      sb.Append(",\"dash\":").Append(ser.Dashed ? "true" : "false");
      sb.Append(",\"y\":[");
      for (int i = 0; i < ser.Y.Count; i++) {
        if (i > 0) sb.Append(',');
        if (!ser.Y[i].HasValue) sb.Append("null");
        else sb.Append(ser.Y[i].Value.ToString("0.###", CultureInfo.InvariantCulture));
      }
      sb.Append("]}");
    }
    sb.Append("]}");
    return sb.ToString();
  }

  static double? NumText(string s) {
    if (string.IsNullOrWhiteSpace(s)) return null;
    double v;
    if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return null;
    if (double.IsNaN(v) || double.IsInfinity(v)) return null;
    return v;
  }

  static double? PeakAreaBest(byte[] data, string name) {
    byte[] pat = Encoding.ASCII.GetBytes(name);
    double? best = null;
    for (int i = 0; i + pat.Length + 88 <= data.Length; i++) {
      bool ok = true;
      for (int j = 0; j < pat.Length; j++) if (data[i + j] != pat[j]) { ok = false; break; }
      if (!ok) continue;
      int pad = (4 - (pat.Length % 4)) % 4;
      double? area = BeDouble(data, i + pat.Length + pad + 80);
      if (!area.HasValue || area.Value < 100 || area.Value > 1e9) continue;
      if (!best.HasValue || area.Value > best.Value) best = area;
    }
    return best;
  }

  static double Median(List<double> xs) {
    xs.Sort();
    int n = xs.Count;
    if ((n % 2) == 1) return xs[n / 2];
    return (xs[n / 2 - 1] + xs[n / 2]) / 2.0;
  }

  static string Csv(string s) {
    if (s == null) return "";
    if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0) return "\"" + s.Replace("\"", "\"\"") + "\"";
    return s;
  }

  static string JsonCount(int index, string[] row) {
    if (index < 0 || row == null || index >= row.Length || string.IsNullOrEmpty(row[index])) return "null";
    double v;
    if (!double.TryParse(row[index], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return "null";
    return v.ToString("0", CultureInfo.InvariantCulture);
  }

  static string Num2(double? v) {
    if (!v.HasValue) return "";
    if (Math.Abs(v.Value) < 0.005) return "0.00";
    return v.Value.ToString("0.00", CultureInfo.InvariantCulture);
  }

  static string Mol(double? area, double? slope, double? intercept) {
    double? v = MolNum(area, slope, intercept);
    if (!v.HasValue) return "";
    return v.Value.ToString("0.###", CultureInfo.InvariantCulture);
  }

  static double? MolNum(double? area, double? slope, double? intercept) {
    if (!area.HasValue || !slope.HasValue || slope.Value == 0) return null;
    double b = intercept.HasValue ? intercept.Value : 0;
    return (area.Value - b) / slope.Value;
  }

  // Nearest SpecView sample. Blank beyond 30 seconds. A Brooks reading below 0 or at 9000 or higher is already blank.
  static void BedAt(List<BedSample> bed, long t, out double? temp, out double? press, out double? inlet, out double? inletH2) {
    temp = null;
    press = null;
    inlet = null;
    inletH2 = null;
    long bestGap = long.MaxValue;
    long bestT = 0;
    bool have = false;
    for (int j = 0; j < bed.Count; j++) {
      long gap = Math.Abs(bed[j].T - t);
      if (gap < bestGap || (gap == bestGap && bed[j].T < bestT)) {
        bestGap = gap;
        bestT = bed[j].T;
        temp = bed[j].Temp;
        press = bed[j].Press;
        inlet = bed[j].Inlet;
        inletH2 = bed[j].InletH2;
        have = true;
      }
    }
    if (!have || bestGap > 30) { temp = null; press = null; inlet = null; inletH2 = null; }
  }

  class BedSample {
    public long T;
    public double? Temp;
    public double? Press;
    public double? Inlet;
    public double? InletH2;
  }

  class MixPoint {
    public long T;
    public double H2, Co, Co2, Ch4;
  }

  static List<MixPoint> ReadMixKnots(string gcFolder, double? mH2, double? bH2, double? mCo, double? bCo, double? mCo2, double? bCo2, double? mCh4, double? bCh4) {
    var knots = new List<MixPoint>();
    if (!Directory.Exists(gcFolder)) return knots;
    var files = new List<string>(Directory.GetFiles(gcFolder, "datafile_*.rst"));
    files.Sort((a, b) => RunNo(Path.GetFileName(a)).CompareTo(RunNo(Path.GetFileName(b))));
    foreach (string f in files) {
      FileInfo info = new FileInfo(f);
      if (info.Length < 1000) continue;
      try {
        byte[] rst = ReadShare(f);
        long wall = (long)Acquired(rst) - EstOffset;
        if (!InRun(wall)) continue;
        double? h2Area, coArea, co2Area, ch4Area;
        ComponentAreas(rst, out h2Area, out coArea, out co2Area, out ch4Area);
        double? h2 = MolNum(h2Area, mH2, bH2);
        double? co = MolNum(coArea, mCo, bCo);
        double? co2 = MolNum(co2Area, mCo2, bCo2);
        double? ch4 = MolNum(ch4Area, mCh4, bCh4);
        if (!h2.HasValue && !co.HasValue && !co2.HasValue && !ch4.HasValue) continue;
        knots.Add(new MixPoint {
          T = wall,
          H2 = h2.HasValue && h2.Value > 0 ? h2.Value : 0,
          Co = co.HasValue && co.Value > 0 ? co.Value : 0,
          Co2 = co2.HasValue && co2.Value > 0 ? co2.Value : 0,
          Ch4 = ch4.HasValue && ch4.Value > 0 ? ch4.Value : 0
        });
      } catch { }
    }
    return knots;
  }

  static void CompositionAt(List<MixPoint> knots, long t, out double h2, out double co, out double co2, out double ch4) {
    h2 = co = co2 = ch4 = 0;
    if (knots == null || knots.Count == 0) return;
    if (t <= knots[0].T || knots.Count == 1) {
      h2 = knots[0].H2; co = knots[0].Co; co2 = knots[0].Co2; ch4 = knots[0].Ch4;
      return;
    }
    int last = knots.Count - 1;
    if (t >= knots[last].T) {
      h2 = knots[last].H2; co = knots[last].Co; co2 = knots[last].Co2; ch4 = knots[last].Ch4;
      return;
    }
    int lo = 0, hi = last;
    while (hi - lo > 1) {
      int mid = (lo + hi) / 2;
      if (knots[mid].T <= t) lo = mid;
      else hi = mid;
    }
    double span = knots[hi].T - knots[lo].T;
    double u = span <= 0 ? 1 : (double)(t - knots[lo].T) / span;
    u = u * u * (3.0 - 2.0 * u);
    h2 = knots[lo].H2 + (knots[hi].H2 - knots[lo].H2) * u;
    co = knots[lo].Co + (knots[hi].Co - knots[lo].Co) * u;
    co2 = knots[lo].Co2 + (knots[hi].Co2 - knots[lo].Co2) * u;
    ch4 = knots[lo].Ch4 + (knots[hi].Ch4 - knots[lo].Ch4) * u;
  }

  // Brooks mixture factor. Percent short of 100 is nitrogen.
  // K = 100 / (H2/fH2 + CO/fCo + CO2/fCo2 + CH4/fCh4 + N2/fN2).
  static double MeterK(double h2, double co, double co2, double ch4, double fH2, double fCo, double fCo2, double fCh4, double fN2) {
    if (h2 < 0) h2 = 0;
    if (co < 0) co = 0;
    if (co2 < 0) co2 = 0;
    if (ch4 < 0) ch4 = 0;
    double sum = h2 + co + co2 + ch4;
    double n2;
    if (sum <= 0) return 1;
    if (sum > 100.0) {
      double s = 100.0 / sum;
      h2 *= s; co *= s; co2 *= s; ch4 *= s;
      n2 = 0;
    } else n2 = 100.0 - sum;
    double den = 0;
    if (h2 > 0) den += h2 / fH2;
    if (co > 0) den += co / fCo;
    if (co2 > 0) den += co2 / fCo2;
    if (ch4 > 0) den += ch4 / fCh4;
    if (n2 > 0) den += n2 / fN2;
    if (den <= 0) return 1;
    return 100.0 / den;
  }

  static double NitrogenMeterK(double h2, double co, double co2, double ch4) {
    return MeterK(h2, co, co2, ch4, 1.008, 0.995, 0.773, 0.763, 1.000);
  }

  static double HydrogenMeterK(double h2, double co, double co2, double ch4) {
    return MeterK(h2, co, co2, ch4, 1.000, 0.987, 0.767, 0.757, 0.992);
  }

  static double? ScaleMeter(double? raw, long t, List<MixPoint> knots, bool hydrogen) {
    if (!raw.HasValue) return null;
    double h2, co, co2, ch4;
    CompositionAt(knots, t, out h2, out co, out co2, out ch4);
    double k = hydrogen ? HydrogenMeterK(h2, co, co2, ch4) : NitrogenMeterK(h2, co, co2, ch4);
    return raw.Value * k;
  }

  static void ScaleBrooks(List<Series> series, List<long> times, List<MixPoint> knots) {
    foreach (var ser in series) {
      bool hydrogen;
      if (Named(ser.Name, "Inlet Brooks H2") || Named(ser.Name, "Inlet Brooks H2 setpoint")) hydrogen = true;
      else if (Named(ser.Name, "Inlet Brooks N2") || Named(ser.Name, "Inlet Brooks N2 setpoint")) hydrogen = false;
      else continue;
      int n = ser.Y.Count < times.Count ? ser.Y.Count : times.Count;
      for (int i = 0; i < n; i++) ser.Y[i] = ScaleMeter(ser.Y[i], times[i], knots, hydrogen);
    }
  }

  static double FeedPct(string s) {
    double v;
    if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
    return v;
  }

  // Mixture K for one Brooks plate. Actual SCCM = meter reading × K.
  // K = 100 / (H2/fH2 + CO/fCo + CO2/fCo2 + CH4/fCh4 + N2/fN2).
  // A feed that does not add to 100 keeps K at 1.
  static double MixtureK(string h2s, string cos, string co2s, string ch4s, string n2s, double fH2, double fCo, double fCo2, double fCh4, double fN2) {
    double h2 = FeedPct(h2s), co = FeedPct(cos), co2 = FeedPct(co2s), ch4 = FeedPct(ch4s), n2 = FeedPct(n2s);
    double total = h2 + co + co2 + ch4 + n2;
    if (total > 0.99 && total < 1.01) {
      h2 *= 100; co *= 100; co2 *= 100; ch4 *= 100; n2 *= 100;
      total *= 100;
    }
    if (Math.Abs(total - 100.0) > 0.5) return 1;
    double den = 0;
    if (h2 > 0) den += h2 / fH2;
    if (co > 0) den += co / fCo;
    if (co2 > 0) den += co2 / fCo2;
    if (ch4 > 0) den += ch4 / fCh4;
    if (n2 > 0) den += n2 / fN2;
    if (den <= 0) return 1;
    return 100.0 / den;
  }

  static double NitrogenMeterK(string h2s, string cos, string co2s, string ch4s, string n2s) {
    return MixtureK(h2s, cos, co2s, ch4s, n2s, 1.008, 0.995, 0.773, 0.763, 1.000);
  }

  static double HydrogenMeterK(string h2s, string cos, string co2s, string ch4s, string n2s) {
    return MixtureK(h2s, cos, co2s, ch4s, n2s, 1.000, 0.987, 0.767, 0.757, 0.992);
  }

  static bool Named(string seriesName, string meter) {
    return seriesName == meter || seriesName.StartsWith(meter + " /", StringComparison.Ordinal);
  }

  static void ScaleSeries(Series ser, double k) {
    if (k == 1) return;
    for (int i = 0; i < ser.Y.Count; i++) {
      if (ser.Y[i].HasValue) ser.Y[i] = ser.Y[i].Value * k;
    }
  }

  static double? AdjustedReading(double? raw, double k) {
    if (!raw.HasValue || raw.Value < 0 || raw.Value >= 9000) return null;
    return raw.Value * k;
  }

  // Both plates can be flowing. A blank meter is left out. Both blank stays blank.
  static double? SumMeters(double? a, double? b) {
    if (!a.HasValue && !b.HasValue) return null;
    return (a.HasValue ? a.Value : 0) + (b.HasValue ? b.Value : 0);
  }

  static string SumCells(string a, string b) {
    double va = 0, vb = 0;
    bool ha = !string.IsNullOrEmpty(a) && double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out va);
    bool hb = !string.IsNullOrEmpty(b) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out vb);
    if (!ha && !hb) return "";
    return Num2((ha ? va : 0) + (hb ? vb : 0));
  }

  static double MolValue(string cell, ref bool any) {
    double v;
    if (!double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
    any = true;
    return v;
  }

  // SpecView stamps are already lab wall clock. TotalChrom acquisition is real UTC.
  // Feed percents are CO, CO2, and CH4 on the calibration sheet.
  // Brooks SCCM stored here is already the meter reading times that plate's K.
  static List<string[]> TableRows(string h2m, string h2b, string com, string cob, string co2m, string co2b, string ch4m, string ch4b, string feedH2, string feedCo, string feedCo2, string feedCh4, string feedN2, out List<string> head) {
    SelectFeed();
    double? mH2 = null, bH2 = null;
    double yFeed = (FeedPct(feedCo) + FeedPct(feedCo2) + FeedPct(feedCh4)) / 100.0;
    double? mCo = NumText(com), bCo = NumText(cob);
    double? mCo2 = NumText(co2m), bCo2 = NumText(co2b);
    double? mCh4 = NumText(ch4m), bCh4 = NumText(ch4b);

    string svDir = SpecViewDir();
    string livePath = Path.Combine(svDir, "livelog.csv");
    string coleFolder = ColeDir();
    string gcFolder = GcDir();
    var knots = ReadMixKnots(gcFolder, mH2, bH2, mCo, bCo, mCo2, bCo2, mCh4, bCh4);

    var bed = new List<BedSample>();
    foreach (var sample in ReadAllSpecViewLogs(svDir, false)) {
      double? temp = null, press = null, inlet = null, inletH2 = null;
      double? v;
      bool any = false;
      if (sample.Values.TryGetValue("Loop1.Process Value", out v) && v.HasValue) { temp = v; any = true; }
      if (sample.Values.TryGetValue("Loop4.Process Value", out v) && v.HasValue) { press = v; any = true; }
      if (sample.Values.TryGetValue("AIs-.Module5 Inp2", out v)) { inlet = AdjustedReading(v, 1); any = any || inlet.HasValue; }
      if (sample.Values.TryGetValue("AIs-.Module5 Inp1", out v)) { inletH2 = AdjustedReading(v, 1); any = any || inletH2.HasValue; }
      if (any) bed.Add(new BedSample { T = sample.T, Temp = temp, Press = press, Inlet = inlet, InletH2 = inletH2 });
    }
    foreach (var row in ReadLiveTail(livePath, bed.Count > 0 ? bed[bed.Count - 1].T : 0)) {
      double? temp = null, press = null, inlet = null, inletH2 = null;
      double dv;
      if (row.Values.TryGetValue("L1PV", out dv)) temp = dv;
      if (row.Values.TryGetValue("L4PV", out dv)) press = dv;
      if (row.Values.TryGetValue("Flow1", out dv)) inlet = AdjustedReading(dv, 1);
      if (row.Values.TryGetValue("Flow2", out dv)) inletH2 = AdjustedReading(dv, 1);
      bed.Add(new BedSample { T = row.T, Temp = temp, Press = press, Inlet = inlet, InletH2 = inletH2 });
    }

    var coleT = new List<long>();
    var coleP = new List<double>();
    var coleC = new List<double>();
    var coleV = new List<double>();
    var coleM = new List<double>();
    ReadColeLogs(coleFolder, coleT, coleP, coleC, coleV, coleM);

    var rows = new List<string[]>();
    if (Directory.Exists(gcFolder)) {
      var files = new List<string>(Directory.GetFiles(gcFolder, "datafile_*.rst"));
      files.Sort((a, b) => RunNo(Path.GetFileName(a)).CompareTo(RunNo(Path.GetFileName(b))));
      foreach (string f in files) {
        FileInfo info = new FileInfo(f);
        if (info.Length < 1000) continue;
        byte[] rst;
        uint acq;
        try {
          rst = ReadShare(f);
          acq = Acquired(rst);
        } catch { continue; }
        long wall = (long)acq - EstOffset;
        if (!InRun(wall)) continue;
        double? h2 = null, co = null, co2 = null, ch4 = null;
        try { ComponentAreas(rst, out h2, out co, out co2, out ch4); }
        catch { continue; }

        int nCole = 0;
        var winP = new List<double>();
        var winC = new List<double>();
        var winV = new List<double>();
        var winM = new List<double>();
        for (int j = 0; j < coleT.Count; j++) {
          if (coleT[j] < wall - 30) continue;
          if (coleT[j] > wall + 30) break;
          nCole++;
          winP.Add(coleP[j]); winC.Add(coleC[j]); winV.Add(coleV[j]); winM.Add(coleM[j]);
        }
        string pCell = "", cCell = "", vCell = "", mCell = "";
        if (nCole >= 10) {
          pCell = Num2(Median(winP));
          cCell = Num2(Median(winC));
          vCell = Num2(Median(winV));
          mCell = Num2(Median(winM));
        }

        double? temp, press, inlet, inletH2;
        BedAt(bed, wall, out temp, out press, out inlet, out inletH2);
        inlet = ScaleMeter(inlet, wall, knots, false);
        inletH2 = ScaleMeter(inletH2, wall, knots, true);

        // 1 L from the reactor outlet to the GC detector. Transit time uses the volumetric flow written on this row.
        string deadCell = "", transitCell = "", leftCell = "";
        string tempExit = "", pressExit = "", inletExit = "", inletH2Exit = "";
        double qShown;
        if (double.TryParse(vCell, NumberStyles.Float, CultureInfo.InvariantCulture, out qShown) && qShown > 0) {
          double transitMin = 1.0 / qShown;
          long transitSec = (long)Math.Round(transitMin * 60.0, MidpointRounding.AwayFromZero);
          long left = wall - transitSec;
          double? tempX, pressX, inletX, inletH2X;
          BedAt(bed, left, out tempX, out pressX, out inletX, out inletH2X);
          inletX = ScaleMeter(inletX, left, knots, false);
          inletH2X = ScaleMeter(inletH2X, left, knots, true);
          inletH2Exit = Num2(inletH2X);
          deadCell = "1";
          transitCell = transitMin.ToString("0.000", CultureInfo.InvariantCulture);
          leftCell = Epoch.AddSeconds(left).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
          tempExit = Num2(tempX);
          pressExit = Num2(pressX);
          inletExit = Num2(SumMeters(inletX, inletH2X));
        }

        string molH2 = mH2.HasValue ? Mol(h2, mH2, bH2) : "";
        string molCo = mCo.HasValue ? Mol(co, mCo, bCo) : "";
        string molCo2 = mCo2.HasValue ? Mol(co2, mCo2, bCo2) : "";
        string molCh4 = mCh4.HasValue ? Mol(ch4, mCh4, bCh4) : "";
        bool anyCarbon = false;
        double yCarbon = MolValue(molCo, ref anyCarbon) + MolValue(molCo2, ref anyCarbon) + MolValue(molCh4, ref anyCarbon);
        string carbonOut = anyCarbon ? yCarbon.ToString("0.###", CultureInfo.InvariantCulture) : "";
        string xCell = "";
        double fInSccm, fOut;
        if (anyCarbon && yFeed > 0
            && double.TryParse(inletExit, NumberStyles.Float, CultureInfo.InvariantCulture, out fInSccm) && fInSccm > 0
            && double.TryParse(mCell, NumberStyles.Float, CultureInfo.InvariantCulture, out fOut)) {
          double fIn = fInSccm / 1000.0;
          double x = 100.0 * (fIn * yFeed - fOut * yCarbon / 100.0) / (fIn * yFeed);
          xCell = x.ToString("0.###", CultureInfo.InvariantCulture);
        }

        string when = Epoch.AddSeconds(wall).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string AreaH2 = h2.HasValue ? h2.Value.ToString("0", CultureInfo.InvariantCulture) : "0";
        string AreaCo = co.HasValue ? co.Value.ToString("0", CultureInfo.InvariantCulture) : "0";
        string AreaCo2 = co2.HasValue ? co2.Value.ToString("0", CultureInfo.InvariantCulture) : "0";
        string AreaCh4 = ch4.HasValue ? ch4.Value.ToString("0", CultureInfo.InvariantCulture) : "0";
        rows.Add(new[] {
          when,
          Path.GetFileName(f),
          AreaH2, AreaCo, AreaCo2, AreaCh4,
          pCell, cCell, vCell, mCell, nCole.ToString(CultureInfo.InvariantCulture),
          Num2(temp), Num2(press), Num2(inlet),
          deadCell, transitCell, leftCell, tempExit, pressExit, inletExit,
          molH2, molCo, molCo2, molCh4,
          carbonOut, xCell,
          Num2(inletH2), inletH2Exit
        });
      }
    }

    head = new List<string> {
      "Injection Time [EST]", "file",
      "h2_area (counts)", "co_area (counts)", "co2_area (counts)", "ch4_area (counts)",
      "Product gas meter pressure (psia)", "Product gas meter temperature (°C)",
      "Product gas volumetric flow (LPM)", "Product gas mass flow (SLPM, N2)",
      "Product gas meter samples (count)",
      "Reactor (°C)", "reactor pressure (psi)", "Inlet Brooks N2 (SCCM)",
      "Dead volume (L)", "Transit time (min)", "Gas left reactor [EST]",
      "Reactor at exit (°C)", "reactor pressure at exit (psi)", "Adjusted inlet mass flow (SCCM)"
    };
    head.Add(mH2.HasValue ? "H2 (mol%)" : "H2 area (counts)");
    head.Add(mCo.HasValue ? "CO (mol%)" : "CO area (counts)");
    head.Add(mCo2.HasValue ? "CO2 (mol%)" : "CO2 area (counts)");
    head.Add(mCh4.HasValue ? "CH4 (mol%)" : "CH4 area (counts)");
    head.Add("Carbon out (mol%)");
    head.Add("Carbon conversion (%)");
    head.Add("Inlet Brooks H2 (SCCM)");
    head.Add("Inlet Brooks H2 at exit (SCCM)");
    return rows;
  }

  public static string BuildTable(string h2m, string h2b, string com, string cob, string co2m, string co2b, string ch4m, string ch4b, string feedH2, string feedCo, string feedCo2, string feedCh4, string feedN2) {
    List<string> head;
    var rows = TableRows(h2m, h2b, com, cob, co2m, co2b, ch4m, ch4b, feedH2, feedCo, feedCo2, feedCh4, feedN2, out head);
    return FormatTable(rows, head, false, NumText(com).HasValue, NumText(co2m).HasValue, NumText(ch4m).HasValue);
  }

  static string FormatTable(List<string[]> rows, List<string> head, bool hasH2, bool hasCo, bool hasCo2, bool hasCh4) {
    var sb = new StringBuilder();
    for (int i = 0; i < head.Count; i++) {
      if (i > 0) sb.Append(',');
      sb.Append(Csv(head[i]));
    }
    sb.Append("\r\n");
    foreach (var row in rows) {
      for (int i = 0; i < row.Length; i++) {
        if (i > 0) sb.Append(',');
        string cell = row[i];
        if (!hasH2 && i == 20) cell = row[2];
        if (!hasCo && i == 21) cell = row[3];
        if (!hasCo2 && i == 22) cell = row[4];
        if (!hasCh4 && i == 23) cell = row[5];
        sb.Append(Csv(cell));
      }
      sb.Append("\r\n");
    }
    return sb.ToString();
  }

  public static string BuildPoints(string h2m, string h2b, string com, string cob, string co2m, string co2b, string ch4m, string ch4b, string feedH2, string feedCo, string feedCo2, string feedCh4, string feedN2) {
    List<string> head;
    var rows = TableRows(h2m, h2b, com, cob, co2m, co2b, ch4m, ch4b, feedH2, feedCo, feedCo2, feedCh4, feedN2, out head);
    int iWhen = head.IndexOf("Injection Time [EST]");
    int iFile = head.IndexOf("file");
    int iTemp = head.IndexOf("Reactor at exit (°C)");
    int iPress = head.IndexOf("reactor pressure at exit (psi)");
    int iFeed = head.IndexOf("Adjusted inlet mass flow (SCCM)");
    int iH2 = head.IndexOf("H2 (mol%)");
    int iCo = head.IndexOf("CO (mol%)");
    int iCo2 = head.IndexOf("CO2 (mol%)");
    int iCh4 = head.IndexOf("CH4 (mol%)");
    int iAreaH2 = head.IndexOf("h2_area (counts)");
    int iAreaCo = head.IndexOf("co_area (counts)");
    int iAreaCo2 = head.IndexOf("co2_area (counts)");
    int iAreaCh4 = head.IndexOf("ch4_area (counts)");
    int iX = head.IndexOf("Carbon conversion (%)");
    int iMass = head.IndexOf("Product gas mass flow (SLPM, N2)");
    int iCarbon = head.IndexOf("Carbon out (mol%)");
    int iInletNow = head.IndexOf("Inlet Brooks N2 (SCCM)");
    int iFeedH2 = head.IndexOf("Inlet Brooks H2 at exit (SCCM)");
    int iH2Now = head.IndexOf("Inlet Brooks H2 (SCCM)");
    double yFeed = (FeedPct(feedCo) + FeedPct(feedCo2) + FeedPct(feedCh4)) / 100.0;
    var sb = new StringBuilder();
    sb.Append('[');
    bool first = true;
    foreach (var row in rows) {
      if (iWhen < 0 || iFile < 0) continue;
      if (!first) sb.Append(',');
      first = false;
      string inletCell = iFeed >= 0 ? row[iFeed] : "";
      if (string.IsNullOrEmpty(inletCell))
        inletCell = SumCells(iInletNow >= 0 ? row[iInletNow] : "", iH2Now >= 0 ? row[iH2Now] : "");
      string h2Cell = iFeedH2 >= 0 ? row[iFeedH2] : "";
      if (string.IsNullOrEmpty(h2Cell) && iH2Now >= 0) h2Cell = row[iH2Now];
      string cin = "null";
      string cout = "null";
      double fInSccm, fOut, yCarbon;
      if (yFeed > 0 && double.TryParse(inletCell, NumberStyles.Float, CultureInfo.InvariantCulture, out fInSccm) && fInSccm > 0)
        cin = (fInSccm * yFeed).ToString("0.###", CultureInfo.InvariantCulture);
      if (iMass >= 0 && iCarbon >= 0
          && double.TryParse(row[iMass], NumberStyles.Float, CultureInfo.InvariantCulture, out fOut)
          && double.TryParse(row[iCarbon], NumberStyles.Float, CultureInfo.InvariantCulture, out yCarbon))
        cout = (fOut * 10.0 * yCarbon).ToString("0.###", CultureInfo.InvariantCulture);
      string when = row[iWhen].Replace(" ", "T");
      sb.Append("{\"when\":\"").Append(when).Append("\"");
      sb.Append(",\"file\":\"").Append(row[iFile]).Append("\"");
      sb.Append(",\"temp\":").Append(iTemp < 0 || string.IsNullOrEmpty(row[iTemp]) ? "null" : row[iTemp]);
      sb.Append(",\"press\":").Append(iPress < 0 || string.IsNullOrEmpty(row[iPress]) ? "null" : row[iPress]);
      sb.Append(",\"feed\":").Append(string.IsNullOrEmpty(inletCell) ? "null" : inletCell);
      sb.Append(",\"feedH2\":").Append(string.IsNullOrEmpty(h2Cell) ? "null" : h2Cell);
      sb.Append(",\"x\":").Append(iX < 0 || string.IsNullOrEmpty(row[iX]) ? "null" : row[iX]);
      sb.Append(",\"h2\":").Append(iH2 < 0 || string.IsNullOrEmpty(row[iH2]) ? "null" : row[iH2]);
      sb.Append(",\"co\":").Append(iCo < 0 || string.IsNullOrEmpty(row[iCo]) ? "null" : row[iCo]);
      sb.Append(",\"co2\":").Append(iCo2 < 0 || string.IsNullOrEmpty(row[iCo2]) ? "null" : row[iCo2]);
      sb.Append(",\"ch4\":").Append(iCh4 < 0 || string.IsNullOrEmpty(row[iCh4]) ? "null" : row[iCh4]);
      sb.Append(",\"h2Area\":").Append(JsonCount(iAreaH2, row));
      sb.Append(",\"coArea\":").Append(JsonCount(iAreaCo, row));
      sb.Append(",\"co2Area\":").Append(JsonCount(iAreaCo2, row));
      sb.Append(",\"ch4Area\":").Append(JsonCount(iAreaCh4, row));
      sb.Append(",\"cin\":").Append(cin);
      sb.Append(",\"cout\":").Append(cout);
      sb.Append('}');
    }
    sb.Append(']');
    return sb.ToString();
  }
}
