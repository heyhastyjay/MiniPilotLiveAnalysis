using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

// Sits in the instrument folder on each computer and copies files from that
// folder into a shared folder. The shared folder is remembered in copy-to.txt
// and can be changed from the prompt or by passing it on the command line.
static class CopyLogs2 {
  static string sourceDir;
  static string exeName;

  static readonly string[] BlockedExtensions = new string[] {
    ".partial", ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".pif",
    ".application", ".msc", ".cpl", ".hta", ".vbs", ".vbe", ".lnk", ".url"
  };

  [STAThread]
  static int Main(string[] args) {
    string exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
    sourceDir = Path.GetDirectoryName(exePath);
    exeName = Path.GetFileName(exePath);
    Console.Title = "CopyLogs2";

    string chosen = GetDestination(args);
    if (chosen == null)
      return 1;

    string destination;
    string here;
    try {
      destination = Normalize(chosen);
      here = Normalize(sourceDir);
    } catch (Exception ex) {
      Console.WriteLine(ex.Message);
      WaitForKey();
      return 1;
    }

    if (string.Compare(destination, here, true) == 0) {
      Console.WriteLine("Pick the shared folder, not the folder this program is in.");
      WaitForKey();
      return 1;
    }
    if (!Directory.Exists(destination)) {
      Console.WriteLine("That folder was not found:");
      Console.WriteLine("  " + destination);
      WaitForKey();
      return 1;
    }

    File.WriteAllText(Path.Combine(sourceDir, "copy-to.txt"), destination);
    Console.WriteLine("Copying files from:");
    Console.WriteLine("  " + here);
    Console.WriteLine("into this folder:");
    Console.WriteLine("  " + destination);
    Console.WriteLine("Leave this window open during the run. Close it to stop.");
    Console.WriteLine("Programs, shortcuts, and script files are left behind.");
    Console.WriteLine();
    for (;;) {
      CopyOnce(here, destination);
      System.Threading.Thread.Sleep(5000);
    }
  }

  static string Normalize(string path) {
    char[] slash = new char[1];
    slash[0] = '\\';
    return Path.GetFullPath(path).TrimEnd(slash);
  }

  static string MakeFull(string path) {
    if (!Path.IsPathRooted(path))
      path = Path.Combine(sourceDir, path);
    return Path.GetFullPath(path);
  }

  // Saved path is confirmed. Yes starts the copy, No picks another folder,
  // Cancel quits. A path on the command line is used without the prompt.
  static string GetDestination(string[] args) {
    for (;;) {
      string folder = "";
      if (args != null && args.Length > 0 && args[0] != null && args[0].Trim().Length > 0)
        return MakeFull(args[0].Trim());

      folder = ReadPrevious();
      bool exists = folder.Length > 0 && Directory.Exists(folder);
      if (exists) {
        DialogResult answer = ConfirmFolder(folder);
        if (answer == DialogResult.Yes)
          return folder;
        if (answer == DialogResult.Cancel)
          return null;
      }

      string picked = BrowseFolder(exists ? folder : "");
      if (picked != null)
        return picked;
      if (exists)
        continue;
      return null;
    }
  }

  static string ReadPrevious() {
    string path = Path.Combine(sourceDir, "copy-to.txt");
    if (!File.Exists(path))
      return "";
    try {
      using (StreamReader reader = new StreamReader(path)) {
        string line = reader.ReadLine();
        if (line == null)
          return "";
        return line.Trim();
      }
    } catch (Exception) {
      return "";
    }
  }

  static DialogResult ConfirmFolder(string folder) {
    using (Form form = new Form()) {
      form.Text = "CopyLogs2";
      form.StartPosition = FormStartPosition.CenterScreen;
      form.FormBorderStyle = FormBorderStyle.FixedDialog;
      form.MaximizeBox = false;
      form.MinimizeBox = false;
      form.ClientSize = new Size(560, 230);
      form.Font = SystemFonts.MessageBoxFont;

      Label title = new Label();
      title.Text = "Copy files to this folder?";
      title.Location = new Point(16, 16);
      title.Size = new Size(528, 20);
      form.Controls.Add(title);

      Label picked = new Label();
      picked.Text = folder;
      picked.Location = new Point(16, 42);
      picked.Size = new Size(528, 48);
      form.Controls.Add(picked);

      Label from = new Label();
      from.Text = "Files will be copied from:\r\n" + sourceDir;
      from.Location = new Point(16, 98);
      from.Size = new Size(528, 48);
      form.Controls.Add(from);

      Button start = new Button();
      start.Text = "Start copying";
      start.DialogResult = DialogResult.Yes;
      start.Location = new Point(16, 180);
      start.Size = new Size(140, 32);
      form.Controls.Add(start);
      form.AcceptButton = start;

      Button change = new Button();
      change.Text = "Choose a different folder";
      change.DialogResult = DialogResult.No;
      change.Location = new Point(168, 180);
      change.Size = new Size(200, 32);
      form.Controls.Add(change);

      Button cancel = new Button();
      cancel.Text = "Cancel";
      cancel.DialogResult = DialogResult.Cancel;
      cancel.Location = new Point(380, 180);
      cancel.Size = new Size(164, 32);
      form.Controls.Add(cancel);
      form.CancelButton = cancel;

      return form.ShowDialog();
    }
  }

  static string BrowseFolder(string start) {
    using (FolderBrowserDialog dialog = new FolderBrowserDialog()) {
      dialog.Description = "Select the shared folder to copy into. Files will be copied from the folder where CopyLogs2.exe is.";
      dialog.ShowNewFolderButton = true;
      if (start != null && start.Length > 0 && Directory.Exists(start))
        dialog.SelectedPath = start;
      if (dialog.ShowDialog() != DialogResult.OK)
        return null;
      if (dialog.SelectedPath == null || dialog.SelectedPath.Trim().Length == 0)
        return null;
      return dialog.SelectedPath;
    }
  }

  static void CopyOnce(string source, string destDir) {
    string[] files;
    try {
      files = Directory.GetFiles(source);
    } catch (Exception ex) {
      Console.WriteLine(" Cannot read folder: " + ex.Message);
      return;
    }
    for (int i = 0; i < files.Length; i++) {
      string name = Path.GetFileName(files[i]);
      if (SkipFile(name))
        continue;
      CopyFile(files[i], Path.Combine(destDir, name));
    }
  }

  static bool SkipFile(string name) {
    if (string.Compare(name, exeName, true) == 0)
      return true;
    if (string.Compare(name, "copy-to.txt", true) == 0)
      return true;
    if (name.IndexOf("README", StringComparison.OrdinalIgnoreCase) >= 0)
      return true;
    string ext = Path.GetExtension(name);
    if (ext == null || ext.Length == 0)
      return false;
    for (int i = 0; i < BlockedExtensions.Length; i++) {
      if (string.Compare(ext, BlockedExtensions[i], true) == 0)
        return true;
    }
    return false;
  }

  // Copy when the shared file is missing or has a different size or timestamp.
  // Write a .partial file first so a reader never sees a half-written log.
  static void CopyFile(string source, string dest) {
    string partial = dest + ".partial";
    try {
      FileInfo srcInfo = new FileInfo(source);
      if (File.Exists(dest)) {
        FileInfo dstInfo = new FileInfo(dest);
        if (dstInfo.Length == srcInfo.Length && dstInfo.LastWriteTimeUtc == srcInfo.LastWriteTimeUtc)
          return;
      }
      using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
      using (FileStream output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None)) {
        byte[] buf = new byte[81920];
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
          output.Write(buf, 0, n);
      }
      File.SetLastWriteTimeUtc(partial, srcInfo.LastWriteTimeUtc);
      if (File.Exists(dest))
        File.Delete(dest);
      File.Move(partial, dest);
      Console.WriteLine(Stamp() + " " + Path.GetFileName(source));
    } catch (Exception ex) {
      try {
        if (File.Exists(partial))
          File.Delete(partial);
      } catch (Exception) {
      }
      Console.WriteLine(Stamp() + " skipped " + Path.GetFileName(source) + " (" + ex.Message + ")");
    }
  }

  static string Stamp() {
    return DateTime.Now.ToString("HH:mm:ss");
  }

  static void WaitForKey() {
    Console.WriteLine("Press Enter to close.");
    Console.ReadLine();
  }
}
