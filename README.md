# Mini Pilot Live Analysis

Live view of the mini-pilot run: SpecView, the Cole-Parmer outlet meter, and the TotalChrom GC. Once the page is open, the charts and tables are the interface. This note is only how to start it, where the files come from, and what to fill in before a run.

## 1. How to start Mini Pilot live view

On the lab computer, start it with `live\open-dashboard.ps1` (or the shortcut that runs that script).

The script starts the local server if it is not already running, then opens the dashboard in the browser at [http://127.0.0.1:8765/](http://127.0.0.1:8765/). If the page does not come up, ask for help before trying anything else. The script will say the same thing.

Before you trust the live charts for a run, enter the feed gas and the calibration gas compositions. Those steps are in section 5.

## 2. Where the data is coming from

The dashboard computer does not talk to the instruments itself. It reads three log streams that the other two lab computers copy onto the shared folder `C:\LabDrop` over the LAN.

| Stream | Folder under `C:\LabDrop` | Files |
| --- | --- | --- |
| SpecView | `SpecViewShareddata\CopyLogsSpecViewData` | `*.LOG` and `livelog.csv` |
| Cole-Parmer outlet meter | `ColePalmerSharedData` | `flowlog-*.log` |
| TotalChrom GC | `TotalChromSharedData\CopyLogsToSharedLabDrop` | `datafile_*.rst` |

Those three folders have to be the ones selected inside Mini Pilot Live Analysis. If a path points somewhere else, that stream stays off the live view. See section 5.

## 3. Notes on Cole-Parmer

The Cole-Parmer mass flow sensor is read through a USB–RS232 adapter with a custom driver. Windows will refuse that driver while driver signature enforcement is on, and then the serial port never appears.

F12 is the one-time boot menu on most of these PCs (which drive to start from). It does not list this option. The choice you want is **Disable driver signature enforcement**, and it is on the Windows Startup Settings screen. The key there is **7** or **F7**.

1. Hold Shift and click Restart, from the Start menu or from the power button on the sign-in screen.
2. Choose Troubleshoot, then Advanced options, then Startup Settings, then Restart.
3. When the Startup Settings list comes up, press **7** or **F7**.

That boot will accept the adapter driver so Cole-Parmer can read the meter. The setting lasts until the next normal restart. After a regular reboot, do this again before the meter will come back on the serial port.

## 4. Shared folder and CopyLogs

`C:\LabDrop` on the dashboard computer is the shared folder. The other two lab computers write the three streams into it.

On each instrument computer, `CopyLogs2.exe` sits in the same folder as that instrument’s log files: SpecView, TotalChrom, and Cole-Parmer each have their own copy next to their own logs. Start `CopyLogs2.exe` on those computers so the logs keep copying for the run.

When CopyLogs asks where to put the files, pick the matching folder inside `C:\LabDrop` (the three folders in the table in section 2). Then, in Mini Pilot Live Analysis, select those same folders so the streams show up in live view.

## 5. What to enter in Mini Pilot Live Analysis

On **Inputs**:

- Check the three folder rows: SpecView, Cole-Parmer outlet meter, and TotalChrom GC. Each one should be the `C:\LabDrop` folder from section 2. Use **Change** if one of them is pointed at an old run or the wrong computer.
- Enter the **feed gas composition** in volume percent. The total is checked against 100%. Click **Save feedgas**.

On **Calibration**:

- Enter the **calibration gas compositions** for the bottles you are actually using, in volume percent. You can type `bal` in the last empty cell of a column and press Enter to fill the remaining balance. Click **Save calibration**.

Both saves go into the run-variables file. The **Settings** tab shows that folder under **Run variables**. The live charts use whatever was saved there.

## 6. GitHub, and where to ask for a change

The program is on GitHub:

[https://github.com/heyhastyjay/MiniPilotLiveAnalysis](https://github.com/heyhastyjay/MiniPilotLiveAnalysis)

Download it from that page with **Code**, then **Download ZIP**, or clone the repository if you are set up for git. Contributions are pull requests on that same repository.

For a change request, a comment, or an idea from the lab, use the dashboard. Open **Settings**, go to **Send a Request**, and fill in the comment box (**Issues, comments or ideas?**). Put your email in the box above it so we can reply. Screenshots can be pasted into the form. Please use that box for feedback on how the live view is working for you, including what is missing or what got in the way during a run.
