### This fork is an experimental work in progress. Modern TinyWall uses WinUI 3 and the legacy TinyWall application uses WinForms; both target .NET 11 and C# 15.

[![.NET 11 Desktop](https://github.com/ShirazAdam/TinyWall/actions/workflows/dotnet-desktop.yml/badge.svg?branch=master)](https://github.com/ShirazAdam/TinyWall/actions/workflows/dotnet-desktop.yml)

[![Automatic Dependency Submission](https://github.com/ShirazAdam/TinyWall/actions/workflows/dependency-graph/auto-submission/badge.svg)](https://github.com/ShirazAdam/TinyWall/actions/workflows/dependency-graph/auto-submission)

[![CodeQL](https://github.com/ShirazAdam/TinyWall/actions/workflows/github-code-scanning/codeql/badge.svg)](https://github.com/ShirazAdam/TinyWall/actions/workflows/github-code-scanning/codeql)

[![Dependabot Updates](https://github.com/ShirazAdam/TinyWall/actions/workflows/dependabot/dependabot-updates/badge.svg)](https://github.com/ShirazAdam/TinyWall/actions/workflows/dependabot/dependabot-updates)

# TinyWall / Modern TinyWall

Modern TinyWall is **4.8.20**; legacy TinyWall and the versioned shared libraries remain **4.8.0**. The Modern TinyWall project version determines the release archives, MSI ProductVersion and GitHub tag after the `master` build, installer and release checks pass. The test project is not separately versioned.

![Modern TinyWall Overview showing protection status, traffic activity and protection modes](Docs/modern-tinywall-overview.png)

*The Overview and application-view captures show Modern TinyWall without a connected TinyWall service. Service-backed data is therefore unavailable; the Processes, Services and Packages captures use search filters with no matches.*

## What's new in Modern TinyWall

- **A refreshed Windows interface:** shield branding, an integrated title bar, coordinated cards and outlined protection-mode tiles. Colours follow Windows light/dark mode, with system colours for contrast themes.
- **Matching protection icons:** the Modern TinyWall shortcut, sidebar, taskbar and notification area share the same shield design. The sidebar, taskbar and notification icons reflect the service mode: blue for normal, green for allow outgoing, red for block all, yellow for learning, and grey for disabled or unavailable.
- **Recognisable applications:** the data usage, connections, processes, services, packages and exceptions lists show application or package icons where available, with a generic icon otherwise.
- **A compact Overview:** protection status, established TCP connection counts, a five-minute traffic chart and all five protection modes. The selected mode reflects verified service state, not an assumed default.
- **Six selectable traffic series:** Internet, local and total upload/download, with smooth filled curves, automatic scaling and an inline legend. Selections are saved immediately and survive restarts.
- **Subtle motion:** animated navigation, page fades and protection-tile hover effects, respecting Windows animation settings. Dashboard sampling pauses while hidden or minimised.
- **Protection health and rule review:** the Overview explains verified firewall and traffic-tracking status; Exceptions flags possible duplicate, broad or ageing rules, and rules whose application file was not found, for review without changing them.
- **Command palette:** press **Ctrl+K** or choose **Search commands** to find Modern TinyWall pages and workflows.
- **Private connection history:** optional local-only history captures sampled active, listening and recent blocked connections. Further opt in to keep sampling in the notification area, or exclude specific executable paths from future observations. History supports 7/30/90-day retention and can be cleared from Activity history or Options.
- **Flexible temporary allowances:** blocked-connection prompts offer 5 minutes, 30 minutes, 1, 4, 9 or 19 hours, or until restart. Temporary exceptions show their expiry status in Exceptions.
- **Session prompt inbox:** repeated observed outbound blocks and pending requests are grouped by executable and destination for later review while Modern TinyWall is running.
- **Rule previews and history:** review exception scope before applying changes and undo a confirmed change only when the service settings still match the recorded revision.
- **First-run guidance and tray status:** a one-time guide explains service status and rule scope; the tray menu uses a compact status line, while the tooltip retains the longer status or action error.
- **Local rule organisation:** add and filter local tags, or select and remove several exceptions in one confirmed service update.
- **Selective rule backup:** back up selected exceptions to a Modern TinyWall rule backup and import one after previewing additions, conflicts and skipped or invalid entries.
- **Connection context:** the blocked prompt checks the executable's embedded signature using Windows trust and cached revocation information; connection details show local address classifications without external lookups.
- **Domain and blocklist insights:** Settings reports the saved hosts and malware port list settings separately from unsaved edits. Blocked Connection details distinguish the observed block from current settings and unknown attribution.
- **History insights:** view the sampled observations for one application or a digest of stored blocked-connection records by application.
- **First observed activity notifications:** optionally receive grouped tray notifications when an application's executable path is first observed in the retained activity history. These are not security verdicts, can be snoozed, and are reviewable from Activity history.
- **Application change notifications:** optionally get a tray notification when an executable that has an application exception is observed with a different file than before. Publisher-signed updates are reported as routine; anything that cannot be verified is shown as unable to verify. Not a malware verdict, and rules are never changed.
- **Data usage budget alerts:** set daily or rolling 30-day limits for all applications or one executable, and get a single tray notification when recorded usage reaches a limit. Alerts never block or throttle traffic.
- **Guided connectivity repair:** choose an application and time window, review its sampled blocked connections and related exceptions alongside the limits of that evidence, then preview the narrowest outbound rule for one destination and confirm it separately. Nothing is changed automatically.
- **Network profiles:** see the networks Windows reports, their Public, Private or Domain category and possible VPN adapters alongside what TinyWall reports; keep named TinyWall profiles (for example home, work and public), preview what a switch changes, confirm it, and undo it. Optional automatic switching by network category or a daily schedule uses the preview but cannot guarantee the effective firewall outcome.
- **WSL and Hyper-V firewall (read-only):** see whether Windows reports its separate Hyper-V firewall as covering WSL, with the source and time of the reading; failed, unsupported or uncertain checks are never shown as "off". Nothing is changed.
- **Improved Connections:** aligned columns, horizontal scrolling on narrower windows, and **Filter/Refresh** from either the button or Enter/Return in the search box.
- **Adjustable tables:** headers remain visible while scrolling, column edges can be dragged to resize, and heading clicks switch between ascending and descending ordering. Each table remembers its widths and sort choice on this PC; new tables default to the first name column, ascending.
- **Task Manager-style grouping:** rows for the same application are grouped under one row showing a total count, such as `chrome.exe (12)`, with an arrow to expand or collapse the group.
- **File information:** right-click an application row or group and choose **Additional information** to inspect its file path, publisher metadata, embedded signature status, versions, size and timestamps.
- **Remembered window size:** resizing and maximising are remembered between launches; **Options → Reset window size** restores the default.
- **More useful reviews:** inspect connection details, filter exceptions by type, policy or age, and export the filtered Data usage table to CSV in its visible order.
- **Configurable Overview and guidance:** choose which summary cards and traffic series to show, or open **Troubleshoot** for diagnostic guidance that does not change firewall settings.
- **Persistent blocked-event counts:** the matching service records observed WFP drop events by local calendar day. The Overview tooltip explains collection coverage; these are not counts of unique connections.

### Modern feature quick guides

These steps use the Modern client. Firewall changes require the matching TinyWall service; legacy TinyWall and the versioned shared libraries remain at **4.8.0**.

**Review or switch a network profile**

1. Open **Network profiles** from the sidebar or **Ctrl+K**. Check **Windows networks** and **What TinyWall applies**; if the service is unavailable or locked, resolve that before trying to switch.
2. Under **Switch profile**, select a stored profile and choose **Preview switch**. Read the allowances, restrictions and temporary rules that would be dropped. The preview is advisory: it does not establish effective rule precedence or guarantee that access will not widen.
3. Choose **Switch profile...** only after reviewing the changes. A potential widening or uncertain result requires a separate acknowledgement. If settings change after the preview, refresh and review again.
4. To create a profile, enter a name under **Create or delete a stored profile**, choose empty or a copy of the active profile's permanent rules and settings, then choose **Create profile...**. The new profile is not active. To reverse an eligible change, select it under **Profile change history**, choose **Review undo of selected change...**, and review the confirmation.

**Optional automatic switching:** under **Network profiles → Automatic switching (optional)**, select profiles for the desired Windows categories, enable **Switch automatically when the network changes**, then choose **Save automatic switching...** and confirm. It is off by default and checks only while Modern is running, including in the notification area. A detected VPN, ambiguous or unknown network, unavailable service, or previewed widening or uncertainty prevents automatic switching. The preview is not a proof of effective filtering: notably, display-off blocking can replace allow rules' remote-address restrictions with the local subnet. Leave automatic switching off if you need a guaranteed no-widening decision. See [Network profiles](#network-profiles) for other limitations.

**Review WSL and Hyper-V coverage**

1. Open **WSL and Hyper-V** in the sidebar and choose **Refresh**.
2. Read the status, source, timestamp, default actions and profile details. An unavailable or uncertain reading is not proof that protection is off.
3. Use **Open Windows Security firewall**, **Hyper-V firewall help** or **WSL networking help** for further review. This page only reads settings: it neither tests traffic nor changes the separate Hyper-V firewall. Linux processes may not match TinyWall's Windows executable exceptions. See [WSL and Hyper-V firewall](#wsl-and-hyper-v-firewall-read-only).

**Review application changes**

1. In **Options → Connection history**, enable **Collect connection history**, then **Notify when an application with an exception changes**. Optionally enable **Keep collecting in the notification area**. Excluded applications are not checked.
2. After an eligible executable is observed, open **Application changes** from the sidebar, command palette, tray menu or notification. The first reading establishes a baseline; later readings compare the current file at that path.
3. Review a listed change before selecting **Mark as reviewed**. Use **Open application exceptions** to inspect rules separately or **Clear kept identities...** to remove the locally kept identities.

The check uses a file hash and Windows' embedded-signature result, not a malware verdict. Unreadable or unverifiable files are reported as such, catalogue-only signatures are not checked, and a running process may still use an earlier file. Firewall rules are not changed.

**Inspect domain and blocklist evidence**

1. Open **Settings** and expand **Blocklist insights** to read the service's saved machine-wide master, hosts and malware-port list settings. Unsaved edits are not the saved reading.
2. In **Connections**, include **Blocked**, choose **Filter/Refresh**, right-click an observed blocked row and choose **Connection details**. Expand **Domain and blocklist evidence**.
3. Treat this as context, not attribution: an observed IP address does not establish a hostname, the deciding filter or whether either blocklist caused the block. The insights do not determine effective rule precedence or provide per-application domain enforcement.

### Application views

The **Processes** and **Services** views let you find running applications and Windows services by name or path. The **Packages** view lists discovered Microsoft Store packages and their publishers and security identifiers.

| Data usage | Connections |
|:--:|:--:|
| <img src="Docs/modern-tinywall-data-usage.png" width="720" alt="Data usage view with period selector, export control and an empty table because the service is unavailable"> | <img src="Docs/modern-tinywall-connections.png" width="720" alt="Connections view with active, listening and blocked filters"> |

| Activity history | Processes |
|:--:|:--:|
| <img src="Docs/modern-tinywall-activity-history.png" width="720" alt="Activity history view with local-history notice and filtering controls"> | <img src="Docs/modern-tinywall-processes.png" width="720" alt="Processes view filtered to a query with no matching processes"> |

| Services | Packages |
|:--:|:--:|
| <img src="Docs/modern-tinywall-services.png" width="720" alt="Services view filtered to a query with no matching services"> | <img src="Docs/modern-tinywall-packages.png" width="720" alt="Packages view filtered to a query with no matching packages"> |

| Exceptions | Settings |
|:--:|:--:|
| <img src="Docs/modern-tinywall-exceptions.png" width="720" alt="Exceptions view with type, policy, age and tag filters"> | <img src="Docs/modern-tinywall-settings.png" width="720" alt="Settings view with general and machine settings; service values are unavailable"> |

| Options |
|:--:|
| <img src="Docs/modern-tinywall-options.png" width="720" alt="Options view with tray, Overview card and connection-history preferences"> |

### Network and firewall feature views

| Network profiles | Application changes |
|:--:|:--:|
| <img src="Docs/modern-tinywall-network-profiles.png" width="720" alt="Network profiles page captured while network and service profile information was still loading"> | <img src="Docs/modern-tinywall-application-changes.png" width="720" alt="Application changes page with notifications off and no saved identities"> |

| WSL and Hyper-V firewall |
|:--:|
| <img src="Docs/modern-tinywall-wsl-hyperv.png" width="720" alt="WSL and Hyper-V page showing Windows-reported firewall settings in a read-only view"> |

*The Network profiles capture shows its loading state; Application changes shows notifications off and no saved identities. WSL and Hyper-V reports Windows settings but does not test WSL traffic.*

The TinyWall service is still required for firewall control and classified traffic tracking. Without it, the dashboard clearly reports unavailable service data and labels total rates as adapter traffic.

TinyWall is a free, lightweight and non-intrusive firewall for Windows. It is designed to harden the built-in Windows Firewall while keeping day-to-day use simple: no drivers required by default and no unnecessary background clutter. Modern TinyWall shows a decision prompt when it detects a blocked outbound connection from an application that has not already been approved.

This fork continues development of TinyWall, with an emphasis on Windows compatibility, responsiveness and additional features.

This repository contains the legacy TinyWall application and the **Modern TinyWall** desktop client. Modern TinyWall uses .NET 11 and WinUI 3 to modernise the user experience while reusing existing firewall, Windows integration, package discovery, service-control and Windows Filtering Platform functionality where practical. The goal is to preserve TinyWall behaviour while improving responsiveness and maintainability.

The applications provide tray-based control for managing firewall modes, application exceptions, service and process rules, Microsoft Store / packaged app rules, connection activity, blocklists, and firewall log entries. They help users allow trusted applications, block unwanted network access, and review network activity without needing to edit Windows Firewall rules manually.

Modern TinyWall uses WinUI 3 dialogue boxes. The legacy WinForms application uses the built-in .NET Windows Task Dialog API, replacing the former third-party wrapper while retaining its prompts, command-link choices, expandable details, progress indicators, and cancellation options.

After installation, Modern TinyWall starts in the notification area when a user signs in. The legacy TinyWall application remains available to open manually; the firewall service continues to run independently.

After an unexpected service failure, Windows attempts to restart the service twice, with a one-minute delay each time. After a third failure, it remains stopped until an administrator starts it manually. TinyWall tracks this restart budget independently because Windows retains its own failure count across manual starts. A manual start after the limit begins a new cycle; restarting Windows also resets TinyWall's counter. A normally requested stop is not counted as a failure.

The Windows service **Recovery** settings change dynamically: all three failure actions show **Restart the Service** while another automatic restart is permitted, then all three show **Take No Action** once both restarts have been used. Starting the service manually after the limit re-enables recovery. **Enable actions for stops with errors** is enabled, so stops that report an error also use this budget. No recovery command or separate watchdog process is used.

Modern TinyWall uses WinUI's animated sidebar selection indicator and fades between views. Navigation animations follow the Windows animation setting and do not run while the window is hidden or minimised.

The refreshed shell and Overview follow the design reference with a shield wordmark, a seamless title bar, coordinated navy surfaces in Windows dark mode and pale blue/white surfaces in light mode, switching with the system theme. Contrast themes use system colours. The compact dashboard has three summary cards, a filled traffic chart with an inline two-row legend, and five outlined protection tiles. Verified service state determines the protection badge and selected tile; unavailable service state never appears as active protection. Active connections counts established IPv4/IPv6 TCP connections. **Blocked today** shows observed WFP drop events from the matching service, or **Unavailable** when its history cannot be read. Summary cards lead to protection modes or Connections. Traffic status details are available from the chart's information button; the subtitle identifies adapter-only totals when classified tracking is unavailable.

The window opens centred within the current monitor's work area, fitting the reference proportions without extending behind the taskbar or beyond the screen. Placement respects secondary-monitor offsets and is reapplied after the first show establishes the monitor's DPI. When you resize or maximise the window, Modern TinyWall remembers its size (and maximised state) for the next launch, clamping it to the current work area; **Options → Reset window size** restores and recentres the default size immediately. Shorter or narrower windows use a shorter chart, reflowed cards/legend and scrolling rather than clipping controls. Protection tiles have subtle hover lift, disabled when Windows animations are off or a contrast theme is active.

The Connections view keeps headers and results aligned, with horizontal scrolling on narrower windows. Press Enter/Return in the search box or select **Filter/Refresh** to reload results using the search text and selected connection types.

The Connections, Data usage, Activity history, Processes, Services, Packages and Exceptions tables share fixed headers and resizable columns. Click any heading to sort by that column; click it again to reverse the direction. Drag the right edge of a heading to resize it, or focus its resize handle and use the left/right arrow keys. Numeric ports and byte totals sort numerically, and date columns sort chronologically. Widths and sorting are saved per table in the local Modern TinyWall options file and restored after navigation or restart. Data usage CSV exports use the visible table order.

The Processes, Services and Packages views omit inactive OK/Cancel footers, leaving more room for their tables. Functional settings and exception actions remain available.

The Processes, Connections, Activity history, Data usage and Exceptions tables group rows that share the same name in the first column, similar to Windows Task Manager. A group row shows the name followed by the number of rows in brackets, plus any values its rows share; select the arrow, double-click the group, or press Right/Left (or Enter/Space) to expand or collapse it. Single rows reserve space for the arrow so their names and icons align with group rows. Expanded rows are indented beneath their group, groups follow the current sort order, names that appear only once stay as ordinary rows, and expanded groups are remembered while the app is open.

Every application table offers **Additional information** in its right-click menu, preserving existing actions. Its read-only modal dialogue presents an application icon and header, clear signature status, and separate file and version cards with aligned, selectable details. It follows the application's theme and loads file details off the UI thread. Groups containing different executable paths offer a file selector rather than attributing one file's publisher or signature to the whole group. Missing or inaccessible files are reported explicitly. Package rows show package metadata, and sampled history explains that it does not retain executable paths; neither guesses an executable from a name. Publisher metadata is not verified identity, embedded signature verification uses cached revocation data, and catalogue-only signatures are not checked. Details describe the current file on disk, not necessarily a running process's loaded image.

The **Activity history** view is available only in Modern TinyWall. In **Options**, **Collect connection history** is off by default. When enabled, it samples roughly every 30 seconds while the window is visible. Also enable **Keep collecting in the notification area** to continue when Modern TinyWall is hidden to the tray; minimising to the taskbar or fully exiting still stops sampling. Existing settings do not automatically opt in to tray sampling.

History stores application names or paths, local and remote addresses, ports, protocol, state and first/last observation times in `%LocalAppData%\ModernTinyWall\connection-history.db`. Entries are pruned on sampling to 7, 30 or 90 days and no more than 5,000 records. In **Options → Excluded applications**, add or remove a full executable path. Matching is case-insensitive after path normalisation and does not resolve alternate paths to the same file (for example, through a junction). If any exclusions are set, observations without a known executable path are also skipped. Exclusions affect future samples only; use **Clear history** to remove already stored records.

Activity history shows whether tracking is active or paused, the last saved sample and the most recent detected gap in the current run. If the service's recent blocked log is unavailable, Windows socket observations can still be saved with partial coverage. A successful response may be empty; the service's recent blocked entries can also predate the current sample. This is not a packet capture or a complete firewall audit log: activity between samples, missed Windows or service data, and periods when the app was closed may not be represented.

Select a history record and choose **Application timeline** to filter by application, or choose **Blocked activity digest** to summarise stored blocked records. Repeated observations of the same connection are coalesced, so first/last seen do not imply continuous activity and digest counts are not firewall-event or connection-attempt counts.

**First observed notifications** are a separate opt-in under **Options → Connection history** and require connection history collection. After a sample is saved, an executable path (compared case-insensitively after normalisation) that has no earlier record in the retained history is *first observed since tracking started* — not first run on this PC, and not suspicious by itself. It may have been active before collection began, between samples, while tracking was paused or Modern TinyWall was closed, or before history was cleared or pruned by retention. The first sample of an empty or cleared history is a silent baseline. Only allowed, listening or active observations with a full executable path are compared; blocked attempts (already covered by prompts and the prompt inbox), packaged applications identified only by package name, and processes identified only by name and PID are never reported, and alternative paths to the same file (for example, junctions) are treated as different. Excluded applications are skipped and removed from the review list. Notifications are grouped and shown at most once every five minutes through the notification area, respecting Windows quiet hours. **Snooze for 1 hour**, **Snooze for 8 hours** or **Resume** in Options (or snooze from the review dialogue); applications observed while snoozed or disabled are listed but never announced later. Select a notification, or **First observed** in Activity history, to review the path, time and first sampled endpoint, or to filter the history to that application. The review list is held in memory only and cleared on exit or when history is cleared; nothing beyond the existing history is stored. Firewall rules and decisions are unchanged.

**Application change notifications** are another opt-in under **Options → Connection history**, and also require connection history collection. When a saved sample observes an executable path that an executable or service exception names (after the same normalisation, ignoring case, excluding history exclusions), Modern TinyWall opens the file without allowing writes, resolves its final path, and from that one handle computes its SHA-256 hash and asks Windows (`WinVerifyTrust`, cached revocation data only) whether its embedded Authenticode signature is trusted; only when it is, the signer's name, organisation and certificate thumbprint are read. The first reading for a path is kept silently as its known identity. Later, a different file signed by the same trusted publisher is reported as a routine update and becomes the known identity; a different publisher, a newly signed file, a removed or untrusted signature, or a changed unsigned file is reported for review and stays pending until you select **Mark as reviewed** on the **Application changes** page (sidebar, command palette, tray menu or the notification). An unreadable, missing, linked (the final path differs), too large (over 1 GB) or in-use file, unavailable revocation data is shown as **unable to verify**, and an unreadable identity store is reported on the page; neither is ever shown as a change. Each new identity is announced once; files are read again only when their size or time stamp changes or after an hour, and at most eight per sample. Notifications are grouped, shown at most once every five minutes, and follow the activity notification snooze; changes found while snoozed are listed but not announced. The check describes the file on disk when it was read, not necessarily a process image that was already running, and Windows files that are catalogue-signed rather than embedded-signed appear as unsigned. Only the path, hash, length, signature state, signer name and thumbprint, and check times are kept, in `%LocalAppData%\ModernTinyWall\application-identities.json`; at most 200 paths are kept, paths that no exception in the active profile names are removed, and **Clear kept identities...** removes them all. This is not a malware verdict, and firewall rules are never changed.
The Exceptions view's rule-health notices are advisory checks for repeated subjects, global or unrestricted policies, and rules older than six months. They do not determine effective firewall precedence or modify rules automatically.

Exceptions also checks each executable and service rule's target file when the list is refreshed, and the **Target file** filter and **Missing targets** review use the result. A rule is reported as **Not found** only when its file is on a ready fixed local drive and the nearest existing folder can be listed without it, which usually means the application was uninstalled or moved. Network and UNC paths, removable, disconnected or unready drives, folders this account cannot list, device or relative paths, paths containing variables or wildcards, and transient file-system errors are reported as **Cannot verify** with the reason, because the rule may still apply. The check runs with your account rather than the service's, so some protected locations are expected to be unverifiable. Package and global rules are not checked. Nothing is removed automatically: confirm the application is gone, filter to the rules, select them and use **Remove selected**, which is confirmed and recorded in Rule history.

Temporary connection allowances use the service's existing durations from five minutes through 19 hours and until restart; the Exceptions view displays their remaining time when it can be calculated. The service's value named `FOR_24_HOURS` is 1,140 minutes, so the Modern client labels it as 19 hours rather than promising 24 hours.

Exception tags are stored in the Modern TinyWall options file on this PC and do not alter firewall policy or follow exported TinyWall settings. They remain attached when edited in Modern TinyWall, but recreating a rule elsewhere can give it a new identity and lose the association. Multiple selected exceptions can be removed together after confirmation; a missing selection or conflicting service update is rejected.

**Exceptions → Back up selected** saves the selected exceptions from the active profile to a `.twrules` file. This Modern-only format is separate from the full TinyWall settings export (`.tws`), which is unchanged. Each entry keeps the service's own exception data — subject, policy (including ports, rule lists and local-network scope) and child-process inheritance — plus the rule's local tags. Temporary allowances are not backed up because their expiry cannot be carried over. **Import backup** reads the file without changing anything and previews every entry as an addition, a conflict with existing rules for the same subject, already present or duplicated, or invalid (for example malformed, unsupported or temporary). Conflicts are skipped unless you choose to replace existing rules for those subjects. Imports go into the active profile in one service update recorded in Rule history, and are refused if the exceptions changed after the preview. Rule identities are kept when unused, otherwise new ones are assigned; tags are restored only for rules the service confirms after saving. Profile membership and rule history are not transferred, and executable or service paths must exist at the same location on the importing PC.

Press **Ctrl+K** or select **Search commands** in the navigation pane to find pages by name or purpose. The first-run guide explains the relationship between the Modern client and the firewall service; it does not install or start the service. High-contrast themes continue to use Windows system colours, and the guide and palette are keyboard-accessible.

The Overview traffic chart uses the same TCP/UDP tracking and Internet/local classification as Data usage. It shows Internet download (blue) and upload (green), local download (yellow) and upload (red), and combined download (pink) and upload (grey). Each smooth curve has a translucent fill down to zero; classified totals are Internet plus local traffic, not additional traffic. Tick the series labels to show any combination, including all six or none. Selections are saved immediately and restored after restarting the application. Rates are calculated from elapsed time between snapshots, with an automatic bandwidth scale based on visible series and five-minute history. Sampling pauses while hidden or minimised. If the service is unavailable, the chart reports the error, marks classified traffic unavailable, and shows adapter counters for total traffic instead; adapter totals can include traffic excluded from classified TCP/UDP tracking.

For Release builds, install `ModernTinyWall.exe` in the same directory as its co-packaged `TinyWall.exe` service binary. The service checks executable paths and accepts only the legacy executable and this co-located modern client; clients from other directories are rejected. Because this check trusts those paths, the installation directory and its executables must not be writable by unprivileged users. The service must be running for classified traffic tracking.

### Blocked-connection dialogue

Modern TinyWall's outbound connection prompt displays the application's name, icon, publisher and description where available, alongside its executable path, protocol and destination. The publisher and description are unverified file metadata; shared executables may host several services.

The prompt also reports whether Windows trusts the executable's embedded signature, using cached revocation data. This does not verify the displayed publisher metadata, prove that a file remains unchanged, or guarantee an application is safe; unsigned, untrusted and unverifiable files are not treated as trusted. Address classifications are local heuristics, not verified ownership or geographical information, and no external lookup is performed.

**Why was this blocked?** presents the observed event and current exceptions for the exact executable path or all applications. Service-specific exceptions sharing that path are identified as possible matches because the event does not establish service identity. A hard block alongside another policy is flagged as a possible conflict, not a determination of effective WFP precedence. Settings may have changed since the event, and package and other rules are not exhaustively matched. A pending connection is identified as awaiting a decision, not as an observed block.

The **Prompt inbox** groups records by executable, protocol, remote address and port. It is session-only and holds at most 128 groups of 128 records; when full, further attempts cannot be retained or grouped and the tray reports the limitation. Repeated prompts are suppressed while a matching prompt of the same kind (pending or observed block) is active and for 30 seconds afterwards. Reviewing a group offers its oldest still-pending connection, or its latest observed block; each pending connection needs its own decision and may expire while waiting. The inbox never automatically allows traffic. Clearing it does not resolve pending requests. Detection is incomplete: only new outbound events exposed by the service's recent log or pending-connection interface while the client is running are captured; initial historical log entries are not imported, and service outages can create gaps.

Prompt rule choices show a confirmation describing the application, direction, destination and duration before the decision is applied. Cancelling denies a still-pending connection without saving a rule. Other Modern TinyWall exception changes show their proposed additions, removals or replacements before saving, including application, direction, addresses, ports and duration where known. Effective precedence is not inferred. A pending connection decision itself cannot be undone; allowing a pending connection happens before saving its rule, so saving may still fail.

**Exceptions → Rule history** records up to 100 Modern TinyWall exception changes locally in `%LocalAppData%\ModernTinyWall\rule-change-history.json`. The file contains rule previews and full service-configuration snapshots, including application paths and network addresses; it is not an audit of changes made by the legacy client or other tools. The oldest completed records are discarded at the limit. A write is refused if its history cannot first be recorded; an interrupted or unconfirmed write is marked as uncertain and cannot be undone. Confirmed changes can be undone only if the service's complete settings and revision still match the recorded result. Undo is also refused if restoring the snapshot would revive an expired temporary exception. The service rechecks the revision when applying undo; any concurrent change is rejected. Restarting the service, changing settings elsewhere, or the service expiring a rule can make an older change ineligible. A communication failure may leave the outcome unknown; inspect current settings rather than retrying blindly.

| Button | Effect |
| --- | --- |
| **Allow all outbound** | Saves a permanent rule allowing this executable to connect out to any IP address or port using any protocol. It does not grant inbound access. |
| **Deny all traffic** | Saves a permanent rule blocking both inbound and outbound traffic for this executable, not just the displayed destination. |
| **Allow IP and port temporarily** | Saves an outbound allowance for this executable to the displayed IP address and port using the displayed protocol. It lasts for the selected duration (five minutes by default) and can cover multiple connection attempts, not just one. |
| **Allow IP and port always** | Saves a permanent outbound allowance for this executable to the displayed IP address and port using the displayed protocol. It does not grant access to other destinations. |
| **Deny once** | Denies this attempt without saving a rule. Later attempts may prompt again. This is also the default choice when dismissing the dialogue. |

These rules apply to every process using the same executable, not just the process that triggered the prompt. Permanent allow choices replace an existing application-wide hard block for that executable; a temporary allowance does not remove it. Other block rules can still take precedence, and existing allowances to other destinations are not revoked by a destination-specific allowance.

**By default, the initial connection attempt is blocked before the dialogue appears**; traffic is not allowed through while you decide. After choosing an allow button, the application may need to retry or be refreshed. Existing approved rules continue to work without prompting. With the optional experimental pending-connection driver below, the original request is held instead of immediately rejected and can proceed after approval if the application has not already cancelled or timed out; unanswered requests are denied after two minutes.

Windows device paths are displayed as drive-letter or mounted-volume paths where Windows can resolve them. If a device has no accessible mount point, the original path is retained rather than guessing.

### Guided connectivity repair

Choose **Connectivity repair** in the sidebar or command palette when an application cannot connect. Pick an application with blocked records in the **Last 15 minutes**, **Last hour** (the default), **Last 24 hours** or **Last 7 days**, or **Choose another executable...** to review one that is not listed. Its blocked records are grouped by protocol, remote address, port and direction, with the number of sampled records and the first and last sample times. **Limits of this evidence** states whether history tracking is switched off or unknown, whether the application or other paths are excluded, whether the window starts before the oldest retained record, and when the history identifies the application only by package, process name or System, from which no path-based rule can be created.

The evidence is the optional connection history, so it exists only if collection was switched on in Options. Samples are taken about every 30 seconds from the service's recent blocked-connection log, which covers only the last five minutes and is cleared when the service restarts. Times are sample times, short-lived or repeated attempts can be missed or merged, and counts are sampled records, not attempts. An empty list does not show that nothing was blocked. A blocked record does not identify the rule or filter that blocked it, or show that the block caused the problem; the page treats it as a lead, not a diagnosis.

The page then lists exceptions for the exact executable path, services hosted in that executable (possible matches only, because the history does not record the service), and all-application exceptions. Rule-list and port-list contents, package rules, other Windows Firewall rules and effective WFP precedence are not evaluated. No rule is previewed if the exceptions cannot be read, the executable or all applications have an active hard block, or the executable already has an unrestricted exception. A permanent rule is not offered where TinyWall would merge it into an existing permanent exception for the executable (local network only, rule list or an unrecognised policy), because that would change or widen the existing exception; temporary allowances remain available. A hard block for a service in the executable is shown as a warning. Expired exceptions are listed but ignored.

Select an observed destination to preview the narrowest rule: outbound only, for every process running that executable path, to that single IP address, protocol and port. Inbound records, protocols other than TCP and UDP, and records without a full executable path, complete IP address or port are refused with an explanation rather than approximated. The duration defaults to 5 minutes; 30 minutes, 1, 4, 9 or 19 hours, until restart, or permanent can be chosen. A temporary rule is the same allowance as the prompt's **Allow IP and port temporarily**, and a permanent rule matches **Allow IP and port always**. Application-wide allowances are not offered here; use Exceptions for those. Each confirmed change covers one destination.

**Review and save rule...** shows the full preview in a separate confirmation; **Cancel** saves nothing. Before saving, the related exceptions are read again. If they have changed since the preview, nothing is saved and the review is refreshed. The rule is then saved through the same guarded path as other exception changes and recorded in Rule change history, and the service rejects the save if its settings changed after the exception store read them. A change made elsewhere in the brief moment between the page's check and that read is not reflected in the preview; Rule change history shows what was saved. When the new history record can be identified, **Undo this change** is offered with the same conditions as Rule change history; otherwise undo it there. Saving may not fix the problem, and the application may need to retry. Firewall mode and other decisions are unchanged.

### Network profiles

Choose **Network profiles** in the sidebar or command palette. **Windows networks** lists each connected network with the category Windows gives it (Public, Private or Domain), whether Windows detects Internet access, and its adapters. A single summary states whether the situation is clear: one connected network with a known category, no network, an unrecognised category, several connected networks (ambiguous, because the network used depends on the destination), or a possible VPN. VPN detection is a best guess from the adapter type (PPP, tunnel or the virtual adapter type many VPN drivers use) and well-known VPN names, including adapters that Windows does not attach to any network. Modern TinyWall reads this from the Windows Network List Manager and never changes the category.

**What TinyWall applies** explains that TinyWall does not use the Windows category: its active profile applies to every adapter, including VPN adapters. It shows the active profile's name and rules (permanent, temporary and hard-block counts, special profiles, **Allow local subnet** and display-off blocking), the firewall mode and the machine-wide hosts-file lock and blocklists, and warns when local subnet traffic is allowed, because that then includes any public network you join. **Stored TinyWall profiles** lists every profile the service has saved. If the service cannot be contacted or is locked, the Windows view still loads and the TinyWall part says why it is unavailable.
Below that, **Switch profile** lets you choose a stored profile and **Preview switch**. The preview lists what would allow more traffic (for example an added allowance, a removed hard block or block rule, a special profile switched on, **Allow local subnet** switched on, display-off blocking switched off, or a rule that is only temporary now becoming permanent), what would allow less, and temporary rules in the target that have expired or date from before the last restart; those are removed rather than revived, because the service only prunes the active profile. **Switch profile...** asks for confirmation, and a switch that allows more traffic also needs a separate acknowledgement. Before saving, the settings are read again and the switch is refused if anything has changed since the preview, if the target profile name is ambiguous, or while TinyWall is in auto-learn mode (which saves learned rules into whichever profile is active). The service then applies the new active profile through its existing guarded settings update, which rejects the save if the settings changed in the meantime and restores the previous settings if applying fails. Firewall mode, the hosts file lock and blocklists apply to every profile and are not changed.

The preview also requires a separate acknowledgement when temporary rules differ, including their expiry, when changed application or special-profile rules could affect child-process inheritance, or when either profile uses display-off blocking. The service can replace allow rules' remote addresses with the local subnet, and live inherited rules may differ. Special-profile contents are not evaluated, so changes involving them are treated conservatively. These cases are not switched automatically; the warning means access may widen, not that it necessarily will.

**Create or delete a stored profile** creates a profile that is stored but not applied: either empty (no rules, no special profiles, local subnet blocked) or a copy of the active profile's permanent rules and settings with new rule identifiers; temporary rules are not copied. To add rules to a stored profile, switch to it and use Exceptions and Settings as usual, since they always edit the active profile. Only inactive profiles can be deleted.

**Automatic switching (optional)** is off by default. Once switched on and confirmed, with a TinyWall profile chosen for Public, Private and/or Domain networks, Modern TinyWall checks while it is running, when the network changes and about once a minute. It switches by itself only when exactly one network is connected, no VPN is detected, Windows reports a known category, and the preview identifies no widening or uncertainty. The preview cannot guarantee effective firewall behaviour: for example, display-off blocking replaces allow rules' remote-address restrictions with the local subnet. A switch identified as widening or uncertain is only suggested in a tray notification for you to review on this page; several networks, an unknown category, a possible VPN, an unavailable service or a refused switch keep the current profile, with one notification per situation.

**Scheduled switching (optional)** selects one existing profile for a daily local-time window, including windows crossing midnight. The start is inclusive and the end exclusive; equal times are invalid. It is off by default and checks only while Modern is running, including in the notification area, at startup and roughly once a minute. If started or resumed inside the window, it considers the current window; missed windows are not replayed. Outside the window, it leaves the current profile unchanged and does not restore an earlier profile. This switches whole profiles, not individual rule groups, and does not enforce bandwidth limits.

Scheduled switching uses the same conservative preview, service revision checks, history and undo as manual switching. It requires one known, non-VPN network and will not automatically apply a switch identified as widening or uncertain. If network-based switching and scheduled switching are both enabled, both pause until one is disabled. A missing or ambiguous target, unavailable service, ambiguous or invalid daylight-saving local time, or a detected change to the clock, network or options during a check prevents that check from switching. The clock and network are rechecked before applying, but those observations and the service update are not atomic; changes immediately afterwards cannot be ruled out. The preview is not a guarantee of effective firewall precedence. Leave both automatic options off if you need that guarantee.

Switches, creations and deletions are listed in **Profile change history** on this page with the complete settings before and after, rather than in the exceptions' Rule change history, which belongs to a component this feature does not change. **Review undo of selected change...** previews what restoring the earlier settings would change and needs the same acknowledgement if it allows more traffic. Undo is refused if the TinyWall settings have changed since, or if the profile it would make active contains temporary rules that have expired or date from before the last restart. A profile change also makes earlier Rule change history entries unavailable for undo, because the settings they recorded have changed.

### WSL and Hyper-V firewall (read-only)

Choose **WSL and Hyper-V** in the sidebar, or **WSL and Hyper-V firewall** in the command palette. Windows 11 version 22H2 (build 22621) and later include a Hyper-V firewall: a separate Windows Firewall policy, with its own settings, per-network-type profiles and rules, for WSL and other Hyper-V based containers. TinyWall's application exceptions, like ordinary Windows Firewall application rules, match Windows executables; Linux processes inside WSL are not Windows executables, so their traffic may not match, or be shown as, a TinyWall exception.

The page runs Windows PowerShell's built-in NetSecurity **Get** commands (`Get-NetFirewallHyperVVMCreator`, `Get-NetFirewallHyperVVMSetting`, `Get-NetFirewallHyperVProfile` and `Get-NetFirewallHyperVRule`, all against the active store) and `Get-Service mpssvc`, as a fixed script with `-NoProfile -NonInteractive -ExecutionPolicy Restricted`, without elevation, and never changes anything. It shows the source and time of the reading, whether Windows reports Hyper-V firewall as enabled for WSL (VM creator `{40E0AC32-46A5-438A-A0B2-2B479E8F2E90}`), the default inbound and outbound actions, the Domain, Private and Public profiles, and how many Hyper-V firewall rules can apply to WSL. It is reported as **Off for WSL** only when Windows explicitly returns `Enabled = False`; an unsupported Windows build or edition, missing commands or PowerShell, access denied, a timeout, an unrecognised result, a missing WSL setting or a stopped Windows Defender Firewall service are shown as unknown or uncertain instead. It also reads, for the current user only, whether WSL distributions are registered, whether the Microsoft Store WSL is installed, and the `firewall` and `networkingMode` keys under `[wsl2]` in `%UserProfile%\.wslconfig`; WSL is never started. Buttons open Windows Security's firewall page and Microsoft's Hyper-V firewall and WSL networking documentation. How the settings filter WSL traffic also depends on the WSL version and networking mode; the page reports configuration and does not test traffic.

### Experimental pending-connection driver

`TinyWall.Driver` adds an opt-in Windows Filtering Platform callout for holding unapproved outbound TCP and UDP connections while Modern TinyWall asks for a decision. TCP authorisation is pended; UDP additionally clones the initial datagram and reinjects it after approval. IPv4 and IPv6 are supported by the source implementation. Existing permits, explicit blocks, and blocklist rules take precedence. This path applies only in Normal mode and is not enabled during display-off blocking.

**This path is experimental and has not been runtime-tested.** It is disabled by default; Modern TinyWall exposes an experimental toggle under Machine settings. The regular installer does not install a driver, and installing the WDK alone does not enable this feature. Only enable it on an isolated test VM after separately installing a suitably signed driver and arranging debugging and recovery. If the driver is unavailable when TinyWall starts, the service logs the failure, disables the opt-in setting and uses the ordinary firewall rules instead. Production driver signing and distribution are not included.

The driver exposes a system/administrator-only device interface, bounds the queue to 128 requests, and denies unanswered requests after two minutes. Modern TinyWall continues polling while a dialogue box is open. Loss of the polling client denies pending requests after a ten-second heartbeat grace period. Full queues, unsupported packet forms (such as raw sockets), or failures remain blocked rather than receiving a temporary blanket permit.

Applications can still cancel or time out their own requests while a prompt is open. Approving a request cannot revive a socket that the application has already closed.
Allow decisions are submitted to the driver before the corresponding rule is saved, so that the rule does not bypass the pending callout. If the decision cannot be confirmed, no allow rule is saved; the connection may nevertheless already have been processed. If saving the rule subsequently fails, the connection may already have been authorised and the error is shown. Other policy changes, reauthorisation and UDP reinjection remain unvalidated; do not rely on this experimental feature for production protection.

Build the unsigned driver artefact from a Visual Studio developer command prompt with the C++ tools, matching Windows SDK, and WDK installed:

```powershell
msbuild TinyWall.Driver\TinyWall.Driver.vcxproj /p:Configuration=Debug /p:Platform=x64
```

The project defaults to SDK/WDK `10.0.28000.0`; override `WindowsTargetPlatformVersion` when using another matching SDK/WDK. `Release` and `ARM64` configurations are also available. Compilation stages an **unsigned, unvalidated** INF, driver and VM-only management script under `TinyWall.Driver\bin\<platform>\<configuration>\package`. It does not install or load the driver.

Before VM installation, generate the catalogue for the target Windows version and architecture with the WDK's Inf2Cat, and sign the driver and catalogue with an appropriate test certificate. Configure test signing and certificate trust **only in the disposable VM**, following Microsoft's [test-signing guidance](https://learn.microsoft.com/windows-hardware/drivers/install/test-signing-driver-packages). These steps require separately supplied signing credentials; the repository contains none. Production deployment requires the applicable Microsoft kernel-driver signing process.

On the isolated Hyper-V VM, use an elevated 64-bit PowerShell session in the signed package directory and run `.\Manage-TestDriver.ps1 -Action Install -IsolatedHyperVTestVm`. Restart the VM, confirm the driver is running, then enable the experimental setting. The script checks for Hyper-V and requests confirmation before making changes. To remove it, first disable the setting, stop the TinyWall service, then run `.\Manage-TestDriver.ps1 -Action Uninstall -IsolatedHyperVTestVm` with the same package and restart if requested. The installer and removal workflow themselves remain unvalidated.

Runtime validation is deferred to a separate Windows 11 Hyper-V VM and must cover TCP/UDP on both IP versions, all decisions, timeouts, client/service exits, policy changes, signing, installation and driver unload.

TinyWall and Modern TinyWall focus on being practical and low-overhead. They use Windows networking and security features rather than replacing them, and aim to keep the user interface responsive while doing heavier discovery and rule-management work in the background.

The staging workflow targets Windows x86, x64 and ARM64. MSI builds target x86 and x64; ARM64 is a staging archive, not a validated native installer.

## Application data usage

Modern TinyWall's **Data usage** view, immediately after Overview, lists applications with recorded TCP/UDP traffic. It shows Total, Internet incoming/outgoing, and Local incoming/outgoing bytes, with search, sorting, and Today, Last 7 days, Last 30 days, and All time filters. The last-7/30-day filters include today and use the machine's local calendar days. Totals combine multiple instances of the same executable path and remain visible after those applications exit.

Automatic refreshes retain the existing rows when usage data has not changed, avoiding unnecessary list updates while still refreshing tracking status and warnings.

The **updated TinyWall service must be installed and running**. Its privileged Windows ETW collector runs independently of the UI; the UI does not need administrator access just to read usage. Daily aggregates are committed to SQLite at `%ProgramData%\TinyWall\data-usage.db` every five seconds and on normal service shutdown. No packet contents or remote-address history are stored. History begins when collection starts, not retroactively. A crash or forced shutdown can lose the most recent uncommitted batch.

Local means private, loopback, link-local, IPv6 unique/site-local, shared-address (`100.64.0.0/10`), and multicast/broadcast addresses. Public remote addresses count as Internet. This is address-based, so private-address VPN traffic counts as Local and VPN/tunnel overhead may be attributed separately. ETW TCP/UDP byte sizes are not billing-grade interface counters: they do not include all link-layer overhead, retransmission events, or other protocols. Loopback traffic can count on both the sending and receiving application.

Shared hosts such as `svchost.exe` are grouped by executable, not separated into services; packaged applications are also identified by their executable path. System traffic has a System row. Events whose executable cannot be resolved (for example, a protected or already-exited process) have an explicit Unattributed traffic row rather than being silently discarded. Collection failures, detected ETW event loss, and interrupted collection are surfaced in the view; incomplete-history warnings persist across service restarts. Period totals only include times when the service was recording.

### Budget alerts

Choose **Data usage → Budget alerts** to add up to 20 budgets. Each applies to all applications or one exact executable path, counts Internet traffic only or Internet plus local traffic, and has a limit in MiB or GiB for **Today** (the local calendar day, resetting at local midnight) or **Rolling 30 days** (today and the previous 29 local days). Calendar-month budgets are not offered because the service provides only today, last 7/30 days and all-time totals; Modern TinyWall does not reconstruct month-to-date usage. Budgets are alert only: nothing is blocked or throttled, and firewall settings are unchanged.

While Modern TinyWall is running, including when hidden in the notification area, it reads the service's totals about once a minute and shows one grouped tray notification for budgets newly reached; selecting it opens Data usage. Turn **Show budget notifications** off to keep statuses without notifications. Nothing is checked while Modern TinyWall is closed; a budget still at or over its limit is reported at the next check. Each budget is reported once per period. Its crossing state is saved in `%LocalAppData%\ModernTinyWall\options.json`, so restarting the app does not repeat an alert. A daily budget re-arms at the next local day, and a rolling budget re-arms only after usage drops below 90% of its limit. Changing or removing a budget, or a new tracking start in the service's usage history, also re-arms it. A reading taken across local midnight is skipped. Saved budgets with invalid or unknown periods, traffic types, paths or limits, duplicates, and any beyond 20 are ignored when loading.

Budget totals use the same service data as this view, so its limits apply: tracking starts when collection began, service downtime and lost events are missing, other protocols and some overhead are excluded, and loopback traffic can count twice as local. Totals usually undercount and are not a provider's measurement. Each budget's status states when tracking began within its period, and shows service warnings or an unavailable reading, which never triggers an alert. Application budgets match the exact normalised executable path; shared hosts such as `svchost.exe` combine all of their services, and System or Unattributed traffic counts only towards all-application budgets.

## Current development focus

- Maintaining the .NET 11 and stable C# 15 projects, including both desktop clients.
- Moving expensive UI-triggered operations off the UI thread where possible.
- Improving tray responsiveness and modernising tray command handling.
- Preserving existing TinyWall firewall behaviour while modernising the surrounding application code.
- Improving blocked outbound connection prompts for unapproved applications.
- Keeping native Windows interop explicit and source-generator friendly for modern .NET builds.

You're welcome to hack and slash at it. Enjoy!

#### Hosted on

 - GitHub -> <https://github.com/ShirazAdam/Tinywall>

## How to build

### Necessary tools

- [Microsoft Visual Studio 2026](https://visualstudio.microsoft.com/vs/)
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0), which builds the projects with C# 15.
- Windows SDK and COM type libraries for TinyWall's firewall and Task Scheduler references.
- The [Visual Studio Installer Projects extension](https://marketplace.visualstudio.com/items?itemName=VisualStudioClient.MicrosoftVisualStudio2022InstallerProjects) is required to build the `TinyWallSetup` MSI project, the sole installer project.

### To build the application

1. Open `TinyWall.slnx` in Visual Studio.
2. Build `ModernTinyWall` to run the modern WinUI 3 client, or build `TinyWall` to run the legacy WinForms application.
3. Visual Studio builds the referenced projects automatically. The legacy project requires Visual Studio MSBuild to resolve its COM references.

### To build an installer

Run `.\installer\build-msi.ps1` to publish both self-contained applications and build **separate x86 and x64 MSIs** using Visual Studio Installer Projects. Use `-Architecture win-x86` or `-Architecture win-x64` to build just one. Isolated copies of `TinyWallSetup\TinyWallSetup.vdproj` select the matching payload and MSI platform and use the Modern TinyWall release version without changing the source project. Outputs are `artifacts\installer\ModernTinyWall-<version>-win-x86.msi` and `ModernTinyWall-<version>-win-x64.msi`, each with a SHA-256 sidecar. Use the x86 MSI on 32-bit Windows and the x64 MSI on x64 Windows. Each includes the catalogue seed, executable shortcuts, administrator-protected installation directory and service installation/removal actions. Building never installs or starts the service. The separate `installer\build-package.ps1` script creates ZIP staging archives for x86, x64 and ARM64, not installers. **There is no native ARM64 MSI or combined installer:** ARM64 remains a ZIP staging package because the current Visual Studio setup tooling does not provide an ARM64 MSI target. Follow the build instructions and VM checklist in [`installer/README.md`](installer/README.md).

The `.NET 11 Desktop` GitHub Actions workflow builds both clients and runs non-live tests in Debug and Release. It builds and validates both MSI architectures in separate jobs on the `windows-2025-vs2026` runner, which includes Visual Studio 2026 and the Installer Projects extension. Each job uploads its architecture-specific MSI and SHA-256 file as a workflow artefact; successful pushes to `master` attach both MSIs to the GitHub release alongside the x86, x64 and ARM64 ZIP archives. The MSIs are unsigned. Build checks do not replace installation, upgrade and service validation in disposable VMs.

### Main projects

- `ModernTinyWall` - modern .NET 11 Windows desktop client.
- `TinyWall` - original / legacy TinyWall application.
- `TinyWall.Core` - shared core functionality.
- `TinyWall.Shared` - shared source files compiled into `TinyWall` and `TinyWall.Core`, which the modern client references.
- `TinyWall.Driver` - separate experimental WDK project for pending outbound authorisation.
- `ModernTinyWall.Exceptions` - modern exception-store functionality.
- `ModernTinyWall.Exceptions.Tests` - automated tests for shared and modern functionality.
- `ModernTinyWall.Windows` - Windows platform helpers and native interop wrappers.
- `ModernTinyWall.Windows.WFP` - Windows Filtering Platform integration.
- `ModernTinyWall.Windows.Services` - Windows service-control helpers.
- `ModernTinyWall.Utilities` - shared utility code for the modernised projects.

### To run automated tests

Run the non-live automated tests from the repository root:

```powershell
dotnet test ModernTinyWall.Exceptions.Tests\ModernTinyWall.Exceptions.Tests.csproj --filter "TestCategory!=LiveETW"
```

The live ETW test is excluded by that filter and by CI. To include it in a disposable VM, run:

```powershell
dotnet test ModernTinyWall.Exceptions.Tests\ModernTinyWall.Exceptions.Tests.csproj
```

The `LiveETW` data-usage smoke test requires an elevated Windows test process; otherwise it is skipped. Run that test only in the disposable VM. Release builds store usage in ProgramData; Debug builds follow TinyWall's existing application-directory data location.

### Blocked-event history

The matching service stores only daily counts in `%ProgramData%\TinyWall\blocked-traffic.db`, without executable paths, addresses or packet contents. It counts WFP classify-drop notifications once at ingestion, independently of the circular Connections log and repeated UI reads. Retries and repeated drops can produce multiple events for one application connection. Other WFP event types are not counted, and notification delivery is not guaranteed to capture every blocked attempt.

History begins when collection starts, not at midnight or retroactively. Service downtime and undelivered notifications are not recovered. Pending counts are committed every five seconds, on reads and on normal shutdown; forced termination can lose the last uncommitted batch and leaves a persistent interruption warning. The Overview tooltip gives the original tracking start and these coverage limitations. A missing, older or failing service never appears as a valid zero.

### Application-only UI previews

Launch the built modern client with `--preview-theme=light` or `--preview-theme=dark`, optionally adding `--preview-reduced-motion`, `--preview-size=1024x768` and `--preview-blocked-connection`. The blocked-connection preview uses the current application and a documentation-only destination; every choice closes the dialogue without saving a firewall rule. Overrides apply only to that process and are not saved or applied to Windows. The size is in physical pixels, limited to the monitor's work area; it does not simulate DPI scaling. Reduced motion disables application-added fades, hover lift and animated scrolling; native controls still follow Windows settings. A real Windows contrast theme takes precedence.

Modern TinyWall can export the currently filtered and sorted Data usage table to CSV. The Exceptions page provides type, policy and creation-age filters, with policy-scope explanations in each row's tooltip. Connection details show the selected live connection and exact-path matching application exceptions; these matches do not guarantee the effective firewall outcome. Overview summary cards can be shown or hidden in Options. The Overview's Troubleshoot button offers safe diagnostic guidance and does not change firewall settings.

In **Settings → Blocklist insights**, the saved machine-wide settings come from the TinyWall service. Both lists are gated by the master switch. The hosts list uses the Windows hosts file for name resolution; malware port rules come from TinyWall's application database. The service may also report entries from an update descriptor already in memory. Those entries do not establish which lists are installed, which filters are loaded or when the lists were last updated.

For an observed block, **Connection details → Domain and blocklist evidence** shows the read-only limits of the record alongside the settings read at review time. Neither the record nor the service settings identify the deciding filter or the connection's hostname. The hosts list is not a per-application domain rule, and the existing application rule API does not expose a hostname condition. Reliable per-application domain enforcement is therefore deferred. Insights do not query DNS, fetch updates, collect new data in the background or change protection.

Settings uses fixed controls that appear immediately, with only configurable special profiles generated dynamically. Values are prefetched at startup and the page is retained in memory, so returning to it does not wait for another service request or discard unsaved edits. Controls remain read-only until values are available, and subsequent reads update them in place. Apply and successful imports reload the values; Cancel discards edits and reloads from the service, including when retrying an unavailable service or checking for changes made elsewhere.

Preview argument handling, motion policy, blocked-history persistence and display validity, traffic fallback/recovery and preferences have offline regression coverage. Actual rendered layout, Windows contrast themes, DPI scaling, live ETW and service/firewall behaviour still require the VM checks; builds and synthetic tests are not a visual or end-to-end pass.

### Known-application catalogue

The runtime catalogue uses SQLite at `%ProgramData%\TinyWall\profiles.db`. Applications, flags and ordered components are stored separately; component definitions retain the existing polymorphic JSON subject/policy encoding inside SQLite so that identity restrictions and firewall policies are preserved. Both clients read the same catalogue without needing write access. Settings and exception configuration remain in their existing JSON files.

On the next service start, an existing `profiles.json` is imported once if `profiles.db` is absent. The original JSON is left untouched as a backup. A clean installation instead uses the validated `catalogue\profiles.db` seed shipped beside the executables. An existing SQLite catalogue is authoritative; corrupt or unsupported databases are reported rather than silently replaced from old JSON. Debug builds use the application directory instead of ProgramData.

Catalogue replacements are validated and written through an atomic file replacement. Downloaded catalogue updates may contain legacy JSON or the new SQLite format; their source hash is retained to avoid repeatedly downloading a JSON update merely because its stored format changed. Human-maintained definitions under `TinyWall\Database` remain JSON source files, not runtime storage.

For repository-only catalogue compilation, the legacy executable has an early command-line entry point which returns before UI, service, settings and Windows Error Reporting initialisation:

```powershell
& .\TinyWall.exe /buildcatalogue .\profiles.json .\catalogue\profiles.db
```

Only the explicit output path is written. Exit code zero indicates success; invalid input fails without replacing a valid output catalogue. The packaging script uses this entry point automatically.

### To update and build the database of known applications

1. Adjust the individual JSON files in the `TinyWall\Database` folder.
2. Start the application with the `/develtool` flag.
3. Use the `Database creator` tab to create the combined SQLite catalogue, `profiles.db`.
4. To use the catalogue in Debug builds, copy it beside the relevant application's executable. The individual authoring definitions remain JSON.

## Contributing

Please feel free to contribute to the project. Fork the repository, make your changes and submit a pull request. All contributions are welcome, whether it's fixing bugs, adding new features, improving documentation, or anything else you think would benefit the project.

## Licence

- All other code and artefacts in the repository are under the DO WHAT THE F*** YOU WANT TO PUBLIC LICENCE. See `LICENCE.txt` for more information.
