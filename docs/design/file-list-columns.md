# The file list's columns and decoding the listed files

Status: design of 2027-01-01, with the lead's seven [decisions](#decisions-of-the-lead) of that day. It designs three 0.7 items of [plan.md](../plan.md#07-gaps-in-the-formats-already-read): "The Columns window", "Columns the user chooses" and "Decoding the listed files after the analysis".

## In short

- **The Columns window** is a modal window with two lists, the available columns and the shown ones. It adds, removes, orders and resets columns. It opens from the View menu and from a menu on the headers.
- **One set of columns** for every folder and format, with stable IDs in the settings file. By default the nine columns that fit the default window.
- **One catalog in the host** says what each column is: its ID, name, unit, value, sort figure and description. The GUI adds widths, cells and the default set.
- **Merged tag columns** (Title, Artist, Album and so on) come from the value a parser marks as such, never from a node's name. Where the tags of a file disagree, the cell says so.
- **Decode Listed Files** is a switch, off by default. Once the list is analyzed, it decodes, verifies and measures the files in the background, the rows in view first, at most four at a time.
- **Results are kept** in a second cache of about 400 bytes a file, with the date and the version that made them. Waveforms and spectrograms are not stored: they would take 13 to 29 GB for 100,000 files.
- **The command line's CSV does not change.** The GUI gets an export of its own.
- **Sorting by two columns** comes back with Shift+click.

## What exists today

- The list has 13 fixed columns (`FileListColumns`). Their starting widths add up to 1,590 px; the default window of 1,400 px leaves the list 1,179 px. So the default window always scrolls sideways.
- A row keeps a `FileSummary`: the host's `ReportSummary`, whether the bitrate varies, why the file was not read, and the correction file's line.
- `ReportSummary` already has the measured and stated figures the CSV writes. The list shows none of them.
- The summary cache (format 10) keeps 50,000 files. Its key has the build, so every update of Encspect analyzes every file again. Each write rewrites the whole store, two seconds after a change.
- The GUI has no export of the list. Only the command line writes CSV.
- The file list never decodes, and no verdict over decoded audio is cached ([decoders.md](decoders.md), [spectral-analysis.md](spectral-analysis.md)). This design changes that rule only where the user turns decoding on.

## What Avalonia's grid offers

Read from the source of `TableView` in Avalonia 12.2.2 (MIT) and its package documentation.

- **Offered:**
  - `Columns`, an `AvaloniaList` that can be changed while the list is shown, or replaced as a whole;
  - per column `Width`, `MinWidth`, `MaxWidth`, `IsVisible`, `CanUserResize` and a template for the header and the cell;
  - dragging the edge of a header, which writes a pixel `Width`.
- **Not offered:**
  - reordering a column by dragging its header;
  - sorting of any kind: today's sort is Encspect's own `FileListView`;
  - frozen columns, so Name scrolls away with the others;
  - a column chooser, saving a layout, or a menu on the headers;
  - virtualization of columns: every row in view makes a cell for every column.
- **What follows:**
  - A column that is not shown is taken out of `Columns`. `IsVisible = false` would still make its cells.
  - A change replaces the whole `Columns` list. Each single insertion or removal rebuilds the headers and all cells in view; a replaced list does so once. `ColumnSizer` listens to the old list's `CollectionChanged`, so it must be told of the new one.
  - Sorting by two columns needs nothing from the grid.
- **Screen readers:** a row's automation name is made of its cells' names or visible texts, in column order. The header class defines no automation peer of its own.

## The Columns window

### Layout

```text
+- Columns ------------------------------------------------------------+
|  Find: [______________]                                              |
|                                                                      |
|  Available Columns               Shown Columns                       |
|  +--------------------------+    +--------------------------+        |
|  | Stream                   |    | Name                     |        |
|  |   Bit Depth              |    | Format                   | [Up]   |
|  |   Channel Mode           |    | Codec                    | [Down] |
|  |   Lost Samples           |    | Duration                 |        |
|  | Tag Contents             |    | Bitrate                  |        |
|  |   Album                  |    | Sample Rate              |        |
|  |   Artist                 |    | Channel Layout           |        |
|  | Decoded Audio            |    | Encoder                  |        |
|  |   Integrated Loudness    |    | Findings                 |        |
|  +--------------------------+    +--------------------------+        |
|              [Add]                  [Remove]                         |
|                                                                      |
|  Integrated Loudness: the loudness of the whole first audio stream   |
|  in LUFS. Needs decoding: turn on Decode Listed Files.               |
|                                                                      |
|  [Reset to Defaults]                             [OK]  [Cancel]      |
+----------------------------------------------------------------------+
```

- **Available Columns** lists the columns not shown, by group and then by name. Find filters it by name as you type.
- **Shown Columns** lists the shown ones in the list's order, from left to right.
- The line below describes the selected column, with the text its header shows as a tooltip.
- **Add** puts a column after the selected shown one, or at the end. **Remove** takes it out. A double-click on an entry does the same.
- **Name** can be moved but not removed, since a row without it cannot be told from the next.
- **Reset to Defaults** restores the default columns, order and widths in the window.
- **OK** applies and saves; **Cancel** and Esc change nothing. The list behind does not change before OK.
- Moving an entry by mouse drag is not in the first version: Avalonia's `ListBox` has no reordering of its own, and the buttons and keys do the job.

### Where it opens from

- View, Columns….
- A context menu on the headers: Hide Column, Fit Columns to Window, Columns…. Hide Column is dimmed for Name.
- Today a right-click on a header opens the row's menu (Open, Copy Path). The headers get a menu of their own, so this ends.

### Widths

- A column starts at its set width or its header's need, whichever is more, as today (`ColumnSizer`).
- Name takes the room left over, until you drag it. That stays.
- A width you drag is saved, and comes back with the next start. Today it is lost when the window closes.
- **Fit Columns to Window** (View menu and header menu) shrinks or widens the shown columns in proportion to fill the list's width, never below what a header needs. If that is not enough, the list still scrolls. It saves every width but Name's, and clears a saved width of Name, which goes on taking the room left and is never made narrower than 180 px.
- **The default set fits the default window.** Name, Format, Codec, Duration, Bitrate, Sample Rate, Channel Layout, Encoder and Findings take 1,126 px of 1,179 with the default font, so Name is 233 px. Step 1 narrowed Format, Codec, Encoder and Findings (100 px, with its counts in a tooltip) for it, since several headers need more than their set widths. Channel Mode, Written by, Tags and Protection are left out. See [decision 1](#decisions-of-the-lead).
- With a wider system font the headers' needs can be larger, and the list scrolls. That is the rule of today.

### Keyboard and screen readers

- Tab goes through Find, Available Columns, Add, Shown Columns, Remove, Up, Down, Reset to Defaults, OK and Cancel.
- In the lists: Up and Down select, Space adds or removes the selected column, Delete removes, Alt+Up and Alt+Down (Option on macOS) move.
- Focus stays in the list after each change, on the next entry, or on the moved one.
- Each list has its label as its automation name; each shown entry is named with its place: "Codec, 3 of 9".
- A polite live region says what a command did: "Codec moved to 2 of 9".
- **Sorting by keyboard** is not possible today, since the grid's headers bring no keyboard handling. View, Sort by lists the shown columns and Clear Sort (step 4).

### What is stored

In `settings.json`, a new field:

```json
"FileListColumns": [
  { "Id": "name" },
  { "Id": "codec", "Width": 190 },
  { "Id": "integrated-loudness" }
]
```

- **Absent** while the user has changed nothing, so a later version's default set reaches them.
- **IDs are fixed** (`sample-rate`, `tag-artist`), in kebab case, and never the header's text. `Width` stands only where the user dragged, or on every shown column but Name after Fit Columns to Window.
- **Settings written by another version:**
  - A new column appears under Available Columns. It is never added to a list the user made.
  - A renamed column keeps its ID, so nothing happens but the new header.
  - An ID that is replaced gets an entry in a small table from old to new.
  - An unknown ID (a newer version's column, read by an older one) is skipped and written back in its place, so a downgrade loses nothing.
  - Duplicates count once; a list without `name` gets it in front.
- **If the sorted column is removed,** the sort is cleared, since no header would show it.
- The settings file is written as today, whole and by rename. With two instances, the last one to save wins.

## The columns

### One catalog

- Each column has: ID, name, unit, group, description, text, sort figure, and whether it needs decoding.
- **Source:** always a field of the host's `ReportSummary`. None reads the tree, and the GUI never looks for a node's name.
- **Sort order:** figures as numbers, texts without regard to case and then by character code. A sort keeps the files' path order for equal values, as today.
- **Empty cells sort last in both directions.** Today they come first in an ascending sort, which would put thousands of not yet decoded files before the first figure. This changes the order of existing columns too.
- **Names** are those the CSV, the detail window and the docs use. So the plan's "Loudness" is Integrated Loudness, and its "Peak" is two columns, Maximum True Peak Level and Sample Peak.
- Text or number and alignment: numbers right, as today.

### The list

"Today" means that `ReportSummary` or the row has the value already; "new" that step 1, 3 or 5 adds it. The default columns are in bold.

| Group | Column | Source | Unit, type | State |
|---|---|---|---|---|
| File | **Name** | the file source | text | today |
| | Folder | the path below the opened folder | text | new |
| | Size | the report root's length | bytes | new |
| | Modified | the file's fingerprint | date | new |
| Stream | **Format** | `Format` | text | today |
| | **Codec** | `Codec` | text | today |
| | Coding Class | `CodingClass` | text | today |
| | Streams | `Streams` | count | today |
| | **Duration** | `Duration` | time | today |
| | Samples | `Samples` | count | today |
| | Lost Samples | `LostSamples` | count | today |
| | **Bitrate** | `AverageBitrate` and the row's `IsVbr` | kbps | today |
| | Compression Ratio | `CompressionRatio` from the first stream's bitrate and PCM size | % | new |
| | **Sample Rate** | `SampleRate` | Hz | today |
| | Bit Depth | `StreamInfo.BitsPerSample` | bits | new |
| | Channel Mode | `ChannelMode` | text | today |
| | **Channel Layout** | `ChannelLayout` | text | today |
| | Object Audio | `HasObjectAudio`, `JocObjectCount` | text | today |
| | Protection | `IsProtected`, tooltip as today | text | today |
| | Correction File | `Correction` | text | today |
| | Extension Bitstream | `Extension` | text | today |
| Software | **Encoder** | `Encoder` and its confidence | text | today |
| | Written by | `Writer` and its confidence | text | today |
| | Processor | `Processor` and its confidence | text | today |
| | Lossy Part | `LossyPart` and its confidence | text | today |
| Findings | **Findings** | errors, warnings, infos | counts | today |
| Stated | Stated Track Gain, Stated Album Gain | `Stated` | dB | today |
| | Stated Gain Reference | `Stated` | text | today |
| | Stated Peak | `Stated` | dBFS | today |
| | Stated Maximum True Peak Level | `Stated` | dBTP | today |
| | Stated Integrated Loudness | `Stated` | LUFS | today |
| | Stated Loudness Range | `Stated` | LU | today |
| | Stated Dialogue Level | `Stated` | dBFS | today |
| Tag Contents | Title, Artist, Album, Album Artist, Composer, Genre | the merged tag fields | text | new |
| | Track, Disc | the same | number, then text | new |
| | Year | the same | number, then text | new |
| | Tag Differences | the fields the file's tags disagree on | text | new |
| | Tags | `Tags`, the tag formats found | text | today |
| Decoded Audio | Verified | `IsVerified` and the checksums | text | new in the list |
| | Integrated Loudness | `IntegratedLoudnessTenths` | LUFS | new in the list |
| | Loudness Range | `LoudnessRangeTenths` | LU | new in the list |
| | Maximum True Peak Level | `TruePeakTenths` | dBTP | new in the list |
| | Sample Peak | `SamplePeakTenths` | dBFS | new in the list |
| | Spectral Cutoff, Spectral Bandwidth, Partial Cutoff, Side Cutoff | the fields of the same names | Hz | new in the list |
| | Nyquist Edge Rate, Inter-Channel Coherence from, Replicated Bands from | the same | Hz | new in the list |
| | Spectral Slope | `SpectralSlopeTenths` | dB/kHz | new in the list |
| | Spectral Holes | `SpectralHolesTenths` | % | new in the list |
| | Clipping Runs, Digital Silence Stretches, Changes of Low Bits Unused | the same | count | new in the list |
| | Decoded on | the cache entry | date and version | new |

- **Not offered:** confidences as columns of their own (they stand in the cell), separate counts of errors, warnings and infos (Findings sorts by them in that order), comments and lyrics (too long for a cell).
- **Later:** shares of the coding figures, such as the share of short blocks or of mid/side stereo. They need a figure the series of several formats share under one name ([coding-graphs.md](coding-graphs.md)). They fit this catalog without a change to it.

### One set, not one per format

- The list mixes formats in one grid, and a grid has one set of columns. A set per format would have to choose by the folder's content, and would switch while rows arrive.
- Most columns hold for every format. Those that do not are empty elsewhere.
- So: one set, grouped in the Columns window. Named sets a user switches between could follow if someone asks ([decision 2](#decisions-of-the-lead)).

### Merged tag columns

**How the values reach the host.** As the stated levels do ([stated-gain.md](stated-gain.md)): the parser that knows a field says what it is.

```csharp
public enum TagFieldKind { Title, Artist, Album, AlbumArtist, Composer, Genre, Track, Disc, Year }

public sealed record TagField(TagFieldKind Kind, string Text, string Carrier, Node Source);
```

- A tag parser puts them on its `TagProbe`; a container's parser hands those of its own metadata to its context. `Report.TagFields` lists them.
- Parsers that change: ID3v1 and ID3v2, APEv1 and APEv2, Lyrics3 v2, Vorbis comments, ASF, MP4, Matroska, WAV and AIFF.
- Matroska states a level for each tag: a title at the album's level is Album, not Title.
- Several values of one field in one tag are joined with "; ".
- At most 64 fields a tag. The summary keeps 256 characters of each value and ends a longer one with "…".
- They are not written to JSON or the CSV, so no golden changes.

**Which tag wins.** The first that has the field, in this order:

1. the format's own metadata (Vorbis comments in FLAC and Ogg, MP4, ASF, Matroska, and APEv2 in Monkey's Audio, Musepack, WavPack, OptimFROG and TAK);
2. ID3v2;
3. APEv2, then APEv1;
4. RIFF `INFO` and AIFF's text chunks;
5. Lyrics3 v2;
6. ID3v1, last because its fields are cut at 30 characters.

Players differ in what they read, so the order is a convention, and the tooltip lists every tag's value.

**When two tags disagree.** "≠" appears only where a person reading both values would call them different. Unicode normalization is left out: invariant mode has none, and the case is too rare for a table of its own. [gui.md](../gui.md#tag-columns) lists what counts as equal; in short:

- a field only one tag has;
- spaces, typographic punctuation and characters nobody sees;
- what a tag of one byte a character cannot hold: a cut ID3v1 field, "?" and the bytes of a code page;
- a year and a date of that year, and "7", "7/12" and "7/0" as a track or disc;
- a list of names and its first entry.

Genre is shown but not compared, since ID3v1 stores a number from a fixed list.

**How it shows:** the winning value, followed by "≠". The tooltip lists each tag with its value, and so does the cell's automation name ("Artist: …; the tags disagree"). Tag Differences names the fields, such as "Title, Year", and sorting by it brings those files together ([decision 3](#decisions-of-the-lead)).

**How common it is:** among 73 different MP3s of the sample folders at hand, 44 have both ID3v2 and ID3v1. In title, artist, album and year, one differs by the letter, only because ID3v1 cut it, and none differs by the rule above. These are sample files, not a music library.

### What it costs

Calculated from the store's layout with typical values (a path of 76 characters):

| | Bytes a file | 10,000 files | 100,000 files |
|---|---|---|---|
| Summary today | 302 to 320 | 3 MB | 30 to 32 MB |
| Summary with the new fields and the tag texts | about 440 | 4.4 MB | 44 MB |
| Decoded figures, in a cache of their own | about 390 | 3.9 MB | 39 MB |

- **Format version:** the summary cache goes from 10 to 11 in step 1 and to 12 in step 3. An old store reads as empty, as always, and is filled again.
- **The limit of 50,000 files is too low.** A folder of 100,000 files never fits, so half of it is analyzed again at each visit. Both caches get a limit of 150,000, about 125 MB on disk together.
- **Memory:** the store is read whole. Texts that repeat (codecs, encoders, artists, albums) are shared when it is read. Step 1 measures load time and memory at 150,000 entries and states them in its pull request.
- **Writes:** each write rewrites the store, so a run over 100,000 files that writes every two seconds would write hundreds of gigabytes. The delay becomes the larger of two seconds and the store's size divided by 256 KiB a second. That is 2 s for a small store and about 2.5 minutes for 39 MB. Only closing the window writes at once, so that a run over a small folder does not rewrite a large store; a crash loses at most that stretch.

## Exporting the list

- **File, Export List** has two entries, Shown Columns… and All Columns…, each with a save dialog for a `.csv` file.
- **Shown Columns** writes the columns in the list's order; **All Columns** writes the whole catalog in its own order.
- Both write the rows the list shows, in its sort order, and start with the full path, since a name alone does not say where a file is.
- Values are raw, with the unit in the header, as in the command line's CSV: seconds, hertz, tenths with a point. So "3:25" in the list is `205.123` under `Duration (s)`.
- Figures that are still missing are empty.
- **The command line's CSV stays byte for byte as it is:** its columns, their order and the numbers of its rows are a contract for scripts. It gains none of the new columns here.
- **One meaning, one text:** a column in both has the same header and cell text in both. A test compares them over the fixtures. The guard against spreadsheet formulas applies to the GUI's export too.

## Decoding the listed files

### The switch

- **Decode Listed Files** is a checkbox beside Include Subfolders, and a check item in the View menu. Off by default.
- **Turning it on** starts with the files already listed. **Turning it off** stops the run and keeps what it found.
- Figures from earlier runs show whether the switch is on or off: reading the cache costs nothing. The switch only says whether missing ones are made.
- The first time it is turned on, the columns Verified, Spectral Cutoff, Integrated Loudness and Maximum True Peak Level are added after Findings, unless they are shown already. Removing them later is final ([decision 4](#decisions-of-the-lead)).
- It is not remembered over a restart, like the two switches beside it ([decision 5](#decisions-of-the-lead)).

### The run

- **Order:** the structure of all listed files first, as today. Then decoding starts.
- **Which files:** those with an audio stream that has a decoder and was not decoded (`Verification.Decoding` is `NotRequested`, the test the detail window uses for Decode Audio). Files hidden by Show Only Audio have no audio and are never in it.
- **What is done:** the file is analyzed again with decoding and every measurement on. All measurements, not only those of the shown columns, so that a column added later needs no second run. The figures beyond the spectrum, the levels, the loudness and the true peak cost about 0.1 s for three minutes of FLAC.
- **Which file next:** the first row in view without figures; then the rows below the view, then those above it, in the list's order. Scrolling or sorting changes what comes next, never what is running.
- **Sorting while it runs:** a list sorted by a decoded column sorts again at most every five seconds, not four times a second, and keeps the selected row and the scroll position. Otherwise rows would jump for hours.
- **How many at a time:** as many as the structure analysis, half the processors and at most four, in one pool for both. A decoding stuck in a read (a drive that does not answer) keeps its place after Stop, so the limit holds; each opened folder has a pool of its own, so only reads stuck in a folder since left come on top of it.
  - **Speed:** each decode uses one core, so half stay free for the rest of the system.
  - **Memory:** see the table below. The worst case is Monkey's Audio at 24 bits, about 96 MiB a decoder by [parallel-decoding.md](parallel-decoding.md), plus the 64 MiB bound of the measurements: about 640 MiB for four.
  - **Disks:** four FLAC files at once read about 40 MB/s, which a hard disk and a home network give.
  - A higher cap waits for measurements on machines with more cores.
- **Work budgets** stay per file, as in every analysis. A crafted file stops at its budget and is reported so; it cannot hold up the run.

### What it takes

Measured with the Release build of 2027-01-01 (JIT) on one core of a shared four-core machine, the better of two runs, on 180 s of stereo music at 44.1 kHz. CPU seconds of the whole process, of which about 0.2 are its start:

| File | Structure only | `--verify` | `--measure` | Measured, per minute of audio | Peak memory |
|---|---|---|---|---|---|
| WAV | 0.25 | 0.25 | 1.69 | 0.5 s | 62 MB |
| FLAC -8 | 0.41 | 0.61 | 2.17 | 0.7 s | 64 MB |
| FLAC, 24 bits at 96 kHz | 0.51 | 1.19 | 2.92 | 0.9 s | 65 MB |
| WavPack | 0.30 | 1.14 | 2.15 | 0.6 s | 64 MB |
| ALAC | 0.49 | 0.54 | 2.35 | 0.7 s | 84 MB |
| TTA | 0.32 | 0.32 | 2.00 | 0.6 s | 69 MB |
| MP3, LAME -V2 | 0.53 | 0.47 | 2.52 | 0.8 s | 114 MB |
| AAC-LC | 0.65 | 0.64 | 2.74 | 0.8 s | 77 MB |
| Opus | 0.96 | 0.96 | 3.04 | 0.9 s | 71 MB |
| Vorbis | 0.48 | 0.47 | 2.31 | 0.7 s | 80 MB |
| AC-3 | 0.69 | 0.68 | 2.47 | 0.8 s | 129 MB |
| WMA Standard | 0.49 | 0.52 | 2.43 | 0.7 s | 82 MB |

- A file of one second takes 51 MB, so most of the memory is the process itself, which the GUI shares among its files.
- **A library:** with tracks of four minutes at 0.7 s a minute, 10,000 files take about 8 CPU hours, or 2 hours with four at a time. 100,000 files take about 20 hours. Calculated, and only if the disk keeps up.
- Each file's structure is analyzed once more before its decoding, which adds 0.25 to 1 s a file (the first column above) to these figures.
- Monkey's Audio costs more: 3.3 to 9.6 s to decode 300 s at its levels from high to insane ([parallel-decoding.md](parallel-decoding.md)), before measuring.

### Status bar, Stop and Continue

- "Decoding 1,234 of 8,000 files, about 2 hours left". The bar runs over the audio's duration, which the structure analysis knows, so one audio book does not stall it. The time left appears after the first minute.
- **Stop** ends the run. Files in progress are given up; everything finished is kept.
- After Stop the button reads **Continue** and the status "Stopped after 1,234 of 8,000 files decoded". Continue goes on with the files that were waiting, and with listed ones without figures that the run has not had. Decode Again while stopped leaves them waiting. This is the pause: a separate one would only save the few seconds of the files in progress.
- **Another folder,** Include Subfolders or Refresh cancels the run before it, as today. Finished figures are in the cache, so a folder opened again goes on where it was.
- The detail window's Decode Audio is independent and runs beside it.

### Errors and changes

- **A file that cannot be read** shows "Not read" with its reason in Verified, and the run goes on. It is not cached, so the next run tries again. The status says "12 files not read" at the end.
- **A network drive that goes away:** when a file fails to read, its folder is checked, off the UI thread. If it is gone, the files below the outermost missing folder leave the run with "The folder ... cannot be reached", instead of failing 8,000 files one by one, and the others go on. If that takes in the opened folder, the run stops and its files wait for Continue.
- **A decoding that throws** (a bug in the host or the system, not a finding) marks its file "Not read" with the reason and names it; the run goes on.
- **A file that changes meanwhile:** its fingerprint is read before and after the decode. If they differ, the result is dropped and the file goes to the end of the queue, once. If it changes again, the cell says "Changed while it was read".
- **A failure of a decoder or measurement** is a finding, as everywhere (`decode.failed`, `measure.failed`).

### What the columns show

- **Verified** is about checksums, never about the audio's quality or origin. Its words are those of the reports:

| Cell | Meaning | Sort |
|---|---|---|
| No | a stored checksum differs | 1 |
| Unknown | checksums are stored, but not all were compared, or none covers all of the audio | 2 |
| No checksum | the stream stores none, as most lossy files | 3 |
| Yes | every stored checksum holds, and one covers all of the audio | 4 |
| Not decoded | no decoder for this coding, or the stream cannot be decoded | last |
| … | waiting for its turn, while a run is on | last |
| empty | no figures, and no run is on | last |

- Its tooltip is the host's sentence (`VerificationText`), then when: "the decoded audio matches the stored checksums; frame CRC-16 1,985 of 1,985, STREAMINFO MD5 1 of 1. Decoded on 2027-01-01 08:53 by Encspect 0.7.0."
- **Figures that do not exist** read "none", not a blank, and the tooltip gives the reason in the words of the detail window: no cutoff found, a stream too short for a loudness, or every block below the gate of -70 LUFS. They sort after the figures.
- **Figures over a part of the audio:** where samples were lost or withheld, or decoding stopped early, the figure ends with "*". The tooltip says how much is missing and why: "covers 3:58 of 4:02; 4 s withheld (checksum failed)" ([damaged-units.md](damaged-units.md)).
- **Findings** include what decoding found, so a checksum that differs shows among the errors. The counts are stored with the decoded figures and added to those of the structure.
- No column colors or rates a figure.

### The cache of decoded figures

- A store of its own beside the summaries (`decoded.bin`), with the same mechanics: one file, a hash at the end, a merge with other instances, a write by rename.
- **Why not in the summary's entry:** the summary goes with every update, since its fields and the code behind them change. Decoded figures took seconds a file to make.
- **Key:** path, fingerprint and companion files, as for the summary, but not the build.
- **Content:** the decoded figures as integers, the verdict and its sentence, the covered and missing samples, the findings decoding added, the time, and the version.
- **After an update** the figures stay and say which version made them ([decision 6](#decisions-of-the-lead)). So a later format of the store has to read the older ones; an older build leaves a later store as it is and keeps nothing.
- **Clear Summary Cache** empties both, and says so in its tooltip.
- **A moved or renamed file** is decoded again. Finding it by its file ID is possible and left for later.

### When a file was verified, and verifying again

- The key sees a change of size, date, ID or the first and last 64 KiB. Damage in the middle that changes none of them leaves an old "Yes" standing.
- So the tooltip and the column **Decoded on** say when. Sorting by it finds the oldest results.
- **Decode Again** in a row's context menu decodes this file now, also with the switch off.
- **View, Decode All Again** does it for the listed files, after a question that names their number.

### Waveforms and spectrograms are not stored

| Per file of 3 minutes | Raw | Compressed (deflate) | 100,000 files, compressed |
|---|---|---|---|
| Spectrogram | 264 to 484 KiB | 135 to 286 KB | 13 to 29 GB |
| Waveform, two channels | 4 to 8 KiB | 1.3 to 3.6 KB | 0.1 to 0.4 GB |

- Measured on three of the files above; the spectrogram's bound is 512 KiB for any length.
- The figures of the list take 39 MB for the same 100,000 files.
- It would save a decode of 2 to 3 s when a file is opened, and the detail window analyzes the file anyway: it never uses the cache, so that what it shows is the file as it is now.
- The waveform alone would be cheap, but one picture without the other helps little.

## Architecture

### In the host

Everything another front end could use; no settings, caches, threads or widths.

- **`SummaryColumns`,** the catalog:

```csharp
public sealed record SummaryColumn(string Id, string Name, string? Unit, SummaryGroup Group, string Description)
{
    public bool NeedsDecoding { get; init; }
    public SummaryValue ValueOf(ReportSummary summary);
}

// Text as the CSV writes it, the figure to sort by, and a note such as how much of the audio it covers.
public readonly record struct SummaryValue(string? Text, double? Number, string? Note);
```

- **`ReportSummary`** gains the file's length, the bit depth, the compression ratio, the merged tag fields, and whether a stream can be decoded.
- **`DecodedSummary`** is a record of its own that `ReportSummary.Decoded` holds, null without decoding. The measured properties and the verdict move into it. A front end can keep it apart from the rest and put it back (`summary with { Decoded = … }`).
- **`ReportCsvWriter`** gets an overload that takes paths with their summaries, where there is one, and columns. The one the command line calls stays.
- **The merge rule** for tags, since a command line option or another GUI would need the same one.
- **Decoding needs nothing new:** `AnalyzeFile` with `DecodeOptions.Measure`, a cancellation token and one thread per call is the whole interface. [library.md](../library.md) gets a paragraph that shows it.

### In the GUI

- The default set, the widths, the cells with their glyphs, tooltips and alignment, and how a value reads in the list ("3:25").
- The Columns window, the settings, the menus, the export dialog.
- Both caches. `SummaryCache` and the new one share one store class, which then has two uses.
- **The queue** (`DecodeRun` is the host's name, so `DecodeQueue`): what is next, the pool, Stop and Continue, the retry. It is a class without a view, tested without one. The host would only gain a scheduler with the GUI's rules in it.
- **`FileRow`** binds a cell to one property, the row's summary, through a converter made from the column. Today every column has its own property, name and comparison in three places.

### Rules that change

- [decoders.md](decoders.md), [spectral-analysis.md](spectral-analysis.md), [parallel-decoding.md](parallel-decoding.md) and [gui.md](../gui.md) say that the file list never decodes. Step 5 changes them to "only where Decode Listed Files is on".
- The summary cache stays free of verdicts; the decoded figures have a cache of their own.

## Steps

Each is a pull request that is useful by itself, with its docs in [gui.md](../gui.md).

1. **The Columns window.** The catalog, the columns whose values exist today plus Folder, Size, Modified, Bit Depth and Compression Ratio, the settings, the header menu, Fit Columns to Window, the new default set, empty cells last, and the cache's new limit and write delay.
   - **Tests:** the window by keyboard and mouse, Cancel, Reset; settings with unknown, doubled, renamed and missing IDs; the default set fits 1,400 px (`FileListLayoutTests`); `CapitalizationTests` over the window and the catalog; every column has a description; the CSV of the command line is unchanged.
   - **What could go wrong:** `ColumnSizer` losing the replaced list; slow scrolling with all columns shown, since the grid makes every cell (a test times it); users missing the four columns that left the default set, which the release notes name.
2. **Export List.** The host's overload and the two menu entries.
   - **Tests:** same header and text as the command line's CSV for every shared column, over the fixtures; order, sort and filter; formulas.
   - **What could go wrong:** a list exported while it still fills in. The export takes the rows as they are, and the status bar says how many are not analyzed yet.
3. **Merged tag columns.** `TagField`, the parsers, the merge, the columns.
   - **Tests:** each carrier's fields from fixtures, files with two and three tags, each rule of equality, Matroska's levels, the limits.
   - **What could go wrong:** many parsers change at once. No golden may move, which shows that only the new list was added.
4. **Sorting by two columns.** Shift+click adds or turns the second column; its arrow carries a "2". View, Sort by for the keyboard. It follows the tag columns, since Album and then Track is its first use.
   - **Tests:** the order with two keys, the headers' marks, a removed column, the menu.
5. **Decode Again, for one file.** `DecodedSummary`, the cache of decoded figures, the decoded columns, the row's command, the texts for missing and partial figures.
   - **Tests:** cells of a verified, a damaged, a silent, a too short and a lossy fixture, one without a decoder; the cache over a changed file, a changed companion and another version; a torn store.
   - **What could go wrong:** figures of a file that changed during the decode, which the two fingerprints catch.
6. **Decode Listed Files.** The queue, the switch, the status bar, Continue, Decode All Again.
   - **Tests,** on the queue with a decoder that waits for the test: rows in view first, after scrolling and sorting too; never more than the limit at once; Stop, Continue and another folder; a folder that goes away; a file that changes once and twice; a run that ends with an unexpected exception.
   - **What could go wrong:** a list that jumps while it sorts; a slow interface (half the processors stay free, and results arrive in batches); a full disk of writes (the delay of step 1).

## Decisions of the lead

Decided on 2027-01-01, each as recommended:

1. **Columns at first:** nine that fit the default window: Name, Format, Codec, Duration, Bitrate, Sample Rate, Channel Layout, Encoder and Findings. Channel Mode, Written by, Tags and Protection move to the Columns window, also for people who have them now.
2. **One set of columns** for every folder, not one per format.
3. **Tags that disagree:** the value of the preferred tag and "≠", with all values in the tooltip, plus a column that names the fields that differ.
4. **The four decoded columns** appear by themselves, once, when Decode Listed Files is first turned on; whoever removes them keeps them removed.
5. **Decode Listed Files is not remembered** when Encspect starts again, like Include Subfolders and Show Only Audio. Figures already made still show.
6. **After an update of Encspect** decoded figures stay, with the date and version that made them, until Decode Again is chosen. A release that corrects a figure says so in its notes.
7. **The list's CSV export** writes what the menu's choice says: the shown columns, or all. The command line's CSV stays as it is.

## What is not known

- How smoothly the grid scrolls with 50 or more columns: step 1 measured 35 (below). Steps 3 and 5 add the rest.
- Whether four files at a time is best on machines with more cores, and on hard disks.
- How often tags disagree in real libraries; the 73 files looked at are samples.

## Measured in step 1

Taken in the headless tests, with software drawing, on a busy 4-core Linux machine, so the times are upper figures.

- **Scrolling,** 3,000 rows in a window of 1,400 by 800 px:

  | | 9 columns | all 35 columns |
  |---|---|---|
  | A page at once (layout) | 37 to 39 ms | 120 to 155 ms |
  | Three rows, as a wheel step (layout and drawing) | about 23 ms | about 31 ms |

  A page jump with every column shown can be noticed; scrolling by wheel stays smooth.
- **A cache of 150,000 entries** (paths of about 76 characters, no stated levels):
  - 53 MB on disk, about 350 bytes a file;
  - read in 0.4 to 0.7 s, once, when first needed;
  - about 150 MB of memory while the window is open, about 1 kB a file;
  - written in 0.5 s, so the delay before a write grows to 3.4 minutes.

## Measured in step 3

- **A cache of 150,000 entries** (paths of about 110 characters; seven fields, each but the album artist in an ID3v2 and an ID3v1 tag):
  - 98 MB on disk against 59 MB without tag fields, about 260 bytes a file more;
  - read in 1.9 s against 1.3 s;
  - about 220 MB of memory against 170 MB, with equal fields of different files held once.
- **Rules added while building,** beyond "Merged tag columns" above: genre numbers are shown as names; an artist list agrees with its first entry; tags of one kind count as one; a Matroska title at the album's level that repeats the segment's title is the track's.

## Measured in step 4

- **100,000 rows** in the headless GUI: sorting by one text column takes 0.66 s, adding a second, numeric column 0.4 s, and 100 rows arriving in a sorted list 3 ms.
- **Rules added while building:** the "2" stands under the arrow, within its width, so no header needs more room; a removed column leaves the sort and the other one stays; View, Then by is the second column's submenu; the sort is still not saved between sessions.

## Measured in step 5

- **Rules added while building:**
  - the cache stores the coverage as the sentence the tooltip shows, not as counts of covered and missing samples;
  - Decode Again also runs the analysis without decoding first, so the row shows the file as it is now and the findings that decoding adds can be told apart;
  - at most as many files are decoded at once as are analyzed at once;
  - the detail window's Decode Audio does not fill the cache: it never uses it.

## Measured in step 6

- **Rules added while building:**
  - Decode Again and Decode All Again go into the run's queue, so Stop ends them too; a file asked for by name goes first;
  - Continue is offered only with Decode Listed Files on;
  - after a stopped analysis the run does not start by itself; Continue decodes the files analyzed by then;
  - an unexpected exception in a decoding stops the run and shows.
