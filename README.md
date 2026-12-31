# Claudive

> The app was called "ClaudeDive" before. On its first start under the new
> name, the old data folder `%LOCALAPPDATA%\ClaudeDive` is moved to
> `%LOCALAPPDATA%\Claudive`, so settings, usage, tasks, memory and logs carry over.

A Windows app that lets Claude work your PC from spoken or typed words. It runs on
your Claude subscription: the app starts the `claude` program that is already
installed and signed in on this PC. No API key is used.

Claudive is a personal tool. It should not be shared or sold together with a
Claude login. It never reads or copies the stored sign-in.

## What it does

- **A small bar that floats on the screen.** Type a request and press Enter, or
  speak. The pin keeps the bar above all other windows.
- **Three ways to work**: *Do* (Claude carries out the task), *Teach* (Claude
  circles and points, you click), *Ask* (Claude answers about the screen and
  touches nothing).
- **Three ways to listen**: push to talk (hold `Shift`), wake word ("Hey Claude"),
  and continuous (open microphone, each finished sentence is sent).
- **An overlay** that shows where Claude clicks, draws circles, arrows and
  labels, and shows captions.
- **Named controls, not only pixels.** Each look at the screen comes with a list
  of buttons and fields from Windows UI Automation, so Claude can click
  "Save" by name.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11, x64
- .NET 10 Desktop Runtime (to run) or the .NET 10 SDK (to build)
- Claude Code CLI (the `claude` program) installed.

Claudive keeps its own Claude sign-in, in `%LOCALAPPDATA%\Claudive\claude`,
apart from Claude Code's. On first start the bar shows **Sign in**: it opens
Claude's own sign-in in your browser, and Claudive connects by itself once it
is done. Claudive never sees your password. Signing out or switching accounts
in Claudive does not sign Claude Code out.

## Build and run

```powershell
dotnet build Claudive.sln
```

```powershell
dotnet run --project src/Claudive.App
```

A ready-to-copy folder is made with:

```powershell
dotnet publish src/Claudive.App -c Release -r win-x64 --self-contained false -o publish
```

Then start `publish\Claudive.exe`.

## Using it

| Control | What it does |
|---|---|
| Text box | Type a request, press Enter. While Claude works, new text steers the running task. |
| **Do / Teach / Ask** | Picks how Claude works. |
| Mic button | Picks the listening mode, or turns voice off. |
| Shrink | Turns the bar into the small floating orb. |
| Pin | Always on top, on or off. |
| Arrow | Shows or hides the activity log. |
| Gear | Model, effort, new session, settings, quit. |
| Send / Stop | Sends the text. Turns into Stop while Claude works. |

### The floating orb

The shrink button turns the bar into a small round orb that can sit anywhere
on the screen and stays on top. Its ring shows the state: green when ready,
amber while Claude thinks, orange while it works, blue while it waits for an
OK, purple when paused. While you speak, the ring moves with your voice and
the words show under it. Click the orb to open the bar, drag it to move it,
right-click it for voice modes, stop, settings and quit. When Claude asks
before a risky step, the bar comes up for the question and the orb returns
after the answer. The orb or the bar is shown at the next start, as left.

### Model and effort

The gear menu picks the model and the effort. The default is Sonnet 5.6 at
low effort.

- **Model**: Haiku 5.5 is the quickest and lightest on your plan. Sonnet 5.6
  is the balance. Opus 5.6 is the strongest and the heaviest on your plan.
  Any other name the claude program accepts can be typed in Settings.
- **Effort**: how long the model thinks before each step: low, medium, high,
  xhigh or max. Low is the fastest and uses the least of your plan. Higher
  effort can help with tricky tasks, at the cost of slower steps.

A change applies from the next request, which starts a fresh session.

Shortcuts (both can be changed in Settings):

- `Ctrl+Alt+Space` brings up the bar. While Claude works, it stops the task.
- `Left Shift` or `Right Shift`, held down, is push to talk (when the mic is set
  to Push to talk). Both can be changed in Settings > Voice.

Claude's work is shown by a halo around the cursor. An orange line around the
whole screen can be turned on in Settings, under Look.

### Stopping

Any of these stops Claude at once and drops the steps that were queued:

- the Stop button
- `Esc` pressed twice
- `Ctrl+Alt+Space`
- saying "stop", "cancel" or "wait" (handled on the PC, no round trip to Claude)

**You always come first.** When you move the mouse or press a key while Claude
is acting, Claude pauses. Say or type "continue" to go on.

### Voice

Speech is turned into text on this PC. Claude never receives audio, and audio is
never written to disk. Silence costs nothing: only finished sentences meant for
Claude are sent.

Three speech engines can be chosen in Settings > Language > Speech model:

1. **TinyASR** (the default, [dkaraush/tinyasr](https://github.com/dkaraush/tinyasr),
   Apache 2.0). It hears English, Bengali, Malay, Burmese, Hindi, Tamil,
   Cantonese, Indonesian, Urdu, French, Italian, Portuguese and Russian. English
   is set at first. *Detect language automatically* finds the language of each
   sentence instead; it is off at first.
2. **Moonshine**, or another local sherpa-onnx model (Whisper, Parakeet or
   SenseVoice). The Moonshine model used here is English only. Models are listed
   at <https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models>.
3. **Windows built-in.** Needs no model. Accuracy is modest.

When the TinyASR models are missing, Moonshine is used, then Windows, and a note
says so.

Models are looked for in this order: *Speech model folder* in Settings,
`%LOCALAPPDATA%\Claudive\models\`, then a `models` folder beside `Claudive.exe` or
in one of the folders above it. When the app folder is copied elsewhere, the
`models` folder has to go with it. TinyASR's files go in `models\tinyasr`, as they
come from the `models` folder of its repository (about 303 MB for all 13 languages):
`silero_vad.onnx.gz`, `tinylid.bin.gz` (language detection), and the packs
`en-es-it-pt`, `en-ru-uk`, `bn`, `id-ms`, `my`, `hi-mr-ur`, `ta-te-kn-ml`, `yue` and
`fr-de` (`.tzf.gz`). A pack that is left out takes its languages with it.

`native\tinyasr\tinyasr.dll` is built from TinyASR's source by
`native\tinyasr\build.ps1`. Rust is needed only to rebuild it.

`sherpa-onnx-moonshine-base-en-int8` (English, about 275 MB unpacked) was
tested on a Ryzen 5 3550H without a GPU: clips of 1.4 to 6 s took 77 to
376 ms each, and all eight test clips were heard right. That is a small,
clean sample, not a measure of real microphone use.

"Hey Claude", stop, continue, yes and no are also understood in the other
languages. The other quick commands below are in English.

**Defaults.** Claudive starts as the small orb, with the microphone on in
wake-word mode: it listens all the time but acts only after "Hey Claude".
Silence and other speech are handled on this PC and use none of your plan.
Windows shows its "microphone in use" icon while the app runs. Push to talk
or voice off can be chosen from the mic button, the orb's menu, or by voice.

**Microphone.** Settings > Voice > Microphone lists every microphone Windows
offers. "Windows default microphone" follows the Windows sound settings. A
chosen microphone is kept by name; if it is unplugged, the Windows default is
used and a note says so. A Bluetooth headset can take about a second to start
(0.8 s was measured for one on the test PC, 0.3 s for the built-in one), so in
push-to-talk mode the first word can be cut if speech starts at once.

**Commands for Claudive itself.** These are handled on this PC at once and
use none of your plan. They count only when said on their own (in wake-word
mode, after "Hey Claude"); a longer sentence goes to Claude as a request.

| Say | Does |
|---|---|
| "shrink", "minimize" | turns the bar into the orb |
| "expand", "open the bar" | opens the bar |
| "use Sonnet", "use Opus", "use Haiku" | changes the model |
| "effort low", "effort high", "effort max" … | changes the effort |
| "new session" | starts a fresh session |
| "pin it", "unpin" | always on top on or off |
| "push to talk", "wake word", "open mic", "voice off" | changes the listening mode |
| "open settings" | opens Settings |
| "do mode", "teach mode", "ask mode" | changes the mode |

**Dictation.** Say "dictate" (or "start dictating"), then speak: each sentence
is typed where the cursor is, in any app, such as the Claude desktop app's chat
box or an email. Claude is not involved and none of your plan is used. While
dictating:

- "new line" starts a new line (Shift+Enter).
- "delete that" removes the last sentence typed.
- "send" presses Enter and ends dictation.
- "stop dictating" or "stop" ends it. It also ends after two quiet minutes.

Nothing is typed into Claudive itself, a blocked app, or a password box, and
text that looks like a card number or a key is not typed. Dictation does not
start while Claude is working on a task.

**Room noise.** In wake-word and open-mic mode the start and end of a sentence
are found by loudness against the room's own noise level, which is learned
while listening (about a third of a second after the microphone opens, and
again when the room changes). A steady sound such as a fan is treated as
noise. Speech has to stand out from the room by a factor of about 2.6. Music
or other voices nearby can still be taken for speech; push to talk is the
safer mode there.

**Live text.** With a local model, the words of a sentence show up dimmed in
the text box while it is still being spoken, about twice a second. They are a
first guess and can change; only the final text is sent to Claude. It works by
reading the phrase so far again on each pass, not by true streaming. It can be
turned off in Settings ("Show words while I speak").

In push-to-talk mode the microphone is opened only while the key is held.

## Safety

- **Before sending** (Settings > Safety): **Ask me** (the default, the confirm
  window) or **Count down**. Count down shows the message and sends it after
  2, 3 (default), 4 or 5 seconds unless you press Esc, click Cancel or say
  "stop". With Count down on, **Always ask before deleting** (on by default)
  keeps the confirm window for deleting and removing. Buying, paying and
  installing always ask. Claude names the kind of each question (send, delete,
  buy, install, other); anything else asks.
- **After a pause** (Settings > Safety): wait for "continue" (the default), or
  resume once the mouse and keyboard rest for 3 seconds.

- Closing is not asked about: "close the window", "close the browser" or
  "close Chrome" is done at once, even with several tabs open. If the app
  itself asks to save changes, Claude tells you and lets you choose.

- Claude is asked to confirm, and Claudive also checks on its own, before a
  click on a button such as Send, Post, Submit, Delete, Buy or Install. The
  question appears in a window of its own, in the upper middle of the screen
  you are using, above every other window, whether the bar, the orb or the pin
  are on or off. It has Deny and Allow buttons, a countdown, and a short sound.
  No answer counts as "no". Esc also answers no; no key answers yes, and the
  window does not take the keyboard, so a key pressed in another app cannot
  allow anything. Claude cannot click the window itself.
- You can answer in your own words, spoken or typed in the bar. Any plain yes
  ("sure", "yeah, do it", "go for it", "no problem, send it", "of course")
  allows it; any plain no ("nah", "not now", "hold on", "absolutely not",
  "don't send it") denies it. Case and punctuation do not matter. A reply that
  mixes the two or adds a condition ("yes, but not that one") is not taken as
  yes: the window shows what it heard and asks "Was that a yes or a no?".
  After each answer Claudive says what happens next ("Okay, going ahead.").

### Stop and go on, in your own words

While Claude works, any plain stop ends the task at once, with no Claude step:
"stop", "okay stop", "that's enough", "cancel that", "hold on a second",
"never mind", "forget it", "let me do it", "don't continue". Typed in the bar,
these work the same way. A request that only names a stop or cancel control
("click the stop button", "cancel my order", "wait for the page to load") is
sent to Claude as a request. When a reply could mean both, stop wins.

After you take over the mouse or keys, Claude pauses. "Keep going", "carry
on", "I'm done", "all yours" or "don't stop" pick the task up again. Claudive
says what it did: "Okay, I stopped." or "Okay, picking up where I left off."
- Passwords, card numbers and API keys are never typed by Claude. Password
  boxes are refused. You are asked to type these.
- Text is typed only into the app Claude last saw as active or last clicked.
  When another window comes to the front in between, nothing is typed and
  Claude is told to look again.
- Apps on the block list (password managers by default) are blacked out in
  screenshots and cannot be clicked.
- Command shells and script files are not started by the `open` tool.
- `Win+L` and `Ctrl+Alt+Delete` are not sent.
- Text on the screen is treated as data, not as orders.
- Claudive does not operate its own windows.
- Admin (elevated) windows, UAC prompts and the lock screen cannot be driven by
  a normal app. That is a Windows rule and it is left in place.

## Privacy

- Screenshots go to Claude through the `claude` program and are not stored by
  Claudive.
- A text-only action log is kept in `%LOCALAPPDATA%\Claudive\logs\`. Typed
  text is not written to it.
- The bar and overlay can be hidden from screen capture (on by default).

## Claudive in screen recordings

Settings > Appearance > **Show Claudive in screen recordings and screenshots** (off by default).
Off: the bar, orb, captions, drawings, pointer glow, screen edge, messages, confirm window and
camera window stay out of recordings, screenshots and screen sharing. On: they show, which suits
demos and tutorials. The change takes effect when Settings is saved.

Claude's own screenshots leave Claudive out either way. With the switch on, Claudive's windows are
left out of capture for the moment each of Claude's screenshots is taken (one per look or step),
then put back. A recording can show a very short gap in Claudive's windows at those moments.

## Usage

The bar shows Claudive's tokens today and the plan's 5-hour use. Settings > Appearance >
Usage on the bar has a switch for each (both on by default); with both off, the bar shows
neither. Settings > Brain > Usage holds the rest:

- **Plan use:** the 5-hour and weekly percentages and when they reset. The `claude` program
  sends them with each request as a `rate_limit_event` line (seen with claude 2.1.353). This
  is not a documented format, so if a later version stops sending it, the row says "Not known
  yet" and the levels below do nothing. The numbers cover all your Claude use, not only
  Claudive's.
- **Tell me at** (Off, 50%, 80%, 90%; default 80%): a caption when a window reaches the level,
  once for each window.
- **Pause and ask at** (Off, 80%, 90%, 95%; default Off): before a new request, Claudive asks
  whether to go on. A yes holds until that window resets. A no or no answer sends nothing.
- **Daily token budget** (moved here from Safety): Claudive stops sending requests when its own
  use today reaches it.

To keep turns fast and usage low, a new task starts a fresh session once the
last one has been idle for a few minutes, so old screenshots are not carried
along.

## Settings and data

Everything lives in `%LOCALAPPDATA%\Claudive\`: `settings.json`,
`usage.json`, `tasks.dat`, `memory.dat`, `personal.dat` (encrypted), `logs\`, `models\`. The folder can be moved with
the `CLAUDIVE_DATA_DIR` environment variable.

## How it is built

```
 mic -> sentence detection -> speech-to-text --+
 typed text -----------------------------------+--> claude -p (stream-json)
                                                       |  tool calls (MCP, 127.0.0.1 only)
                                                       v
                  look | act | open | windows | clipboard | annotate | say | confirm | task
                                                       |
                              safety gate (stop, user first, confirm, block list)
```

| Project | Role |
|---|---|
| `src/Claudive.App` | The bar, overlay, tray icon, settings, self-test |
| `src/Claudive.Core` | Claude session, tool server, input, capture, UI Automation, voice, safety, usage |
| `tests/Claudive.Tests` | Unit tests |
| `tests/FakeClaude` | A stand-in for the `claude` program, used by the self-test |

## Tests

```powershell
dotnet test tests/Claudive.Tests
```

End-to-end self-test. It opens a practice window, moves the mouse and types for
about half a minute, and needs no sign-in. Results and screen captures are
written to the folder given:

```powershell
src\Claudive.App\bin\Debug\net10.0-windows\Claudive.exe --selftest C:\Temp\cd-selftest --fake tests\FakeClaude\bin\Debug\net10.0\FakeClaude.exe
```

Voice check with computer-spoken phrases (no microphone, no sound played).
`--engine windows` forces the Windows engine, and `--wavs <folder>` also
transcribes and times the 16 kHz mono WAV files in a folder:

```powershell
src\Claudive.App\bin\Debug\net10.0-windows\Claudive.exe --voicetest C:\Temp\cd-voicetest
```

One real request to Claude, start to finish. It needs the sign-in and uses a
little of the plan (about 7,000 to 27,000 tokens in the runs made so far, most
of them cache writes and reads). Every "may I?" question is answered no. The
steps, token counts, what Notepad holds and a final screen capture are written
to the folder given:

```powershell
src\Claudive.App\bin\Debug\net10.0-windows\Claudive.exe --livetest C:\Temp\cd-livetest --ask "Open Notepad and type hello"
```

Handshake between the installed `claude` program and the tool server (opt-in):

```powershell
$env:CLAUDIVE_REAL_CLI = "1"; dotnet test tests/Claudive.Tests --filter RealCli
```

## Limits

- Claude sees screenshots and text, not a live video feed. Each step is a look,
  then an action. It is slower than a person at the mouse.
- Games and apps that draw their own controls give little or nothing to UI
  Automation. Claude then works from the picture alone.
- The Windows built-in speech engine mishears longer sentences, and in a test
  with steady room noise mixed in it returned no text at all. A local model is
  the better choice for wake-word and open-mic listening.

## Speed

- A fresh claude process is started in the background once the 3-minute
  follow-up window ends, so the next request does not wait for start-up.
- For a last step with a certain outcome (typing, keys, opening an app),
  Claude sends its closing words in the tool's "done" field. If the steps go
  through, Claudive shows them and ends the task without another Claude call.
  Claude does not look at the screen after such a step.
- For spoken requests, the screen is read while the speech is turned into
  text. The look is used only if the same window is still in front.
- The live test (`--livetest <dir> --ask "<request>"`) records a timing trace:
  screen look, request sent, model replies, tool calls and their times.

## Context and misheard names

- Quick commands act on the window you mean, at once, with no Claude step:
  "close the window", "close it" (the window in front; with several open,
  the front one), "close WhatsApp", "close the folder", "minimize it",
  "restore it" (the window last minimized), "maximize this", "switch to the
  browser", "close the tab", "new tab", "go back", "refresh", "scroll down",
  "zoom in", "minimize everything", "show the desktop". A name that matches no
  open window, and anything longer, goes to Claude.
- With several windows of the same app open, the one in front is meant.
- "Open Chrome" first looks for Chrome among the open windows, minimized ones
  on the taskbar too. If it is there, that window comes to the front. If not,
  the app is started. This holds for every app, for a request that starts
  while you still speak, and for Claude's own open tool. "Open a new Notepad"
  or "open another window" starts one more. A window counts only when it
  belongs to that app, by its taskbar id or program file, not by its title
  alone. "Close Chrome" finds the window the same way, minimized or not.
- "Click Save", "press the Green button" or "tap Settings" presses the control
  of that name in the window in front, with no Claude step. It works in Do mode
  and only for one clear match. Claude takes over when there is no match, when
  two controls share the name, and for names whose meaning depends on the
  screen, such as OK, Yes, Next, Continue, Remove or Share. Send, Delete, Buy
  and Install must be said as they are and still ask first. "Press Enter" and
  "press Ctrl S" are keys, so they go to Claude.
- Buttons, links, menu items, tick boxes, choices and tabs are told to press
  themselves through Windows UI Automation, for Claude's clicks as well. The
  pointer stays where it is and a ring shows what was pressed. At the
  Deliberate speed the pointer still moves there, so it can be followed. The
  mouse is used when a control does not support this, and for right clicks,
  double clicks and clicks with Ctrl or Shift.
- App names are matched to the Start menu with room for mishearing:
  "whasapp" opens WhatsApp, "claud" or "cloud" opens Claude, "anti-gravit"
  opens Antigravity, "browser" opens the default browser. Claude's open tool
  uses the same matching. Programs that run commands (PowerShell, Command
  Prompt, Terminal, WSL) are never started this way.
- Claude is told to read "it", "this", "that" and "the window" from the
  screen and the conversation, and to act on the closest guess for a misheard
  name instead of asking again.
- A bare "minimize", "bigger" or "smaller" now acts on the window or page in
  front. To shrink Claudive itself, say "minimize Claudive" or "orb mode".

## Captions (were "Toasts")

- Claude's short replies show as a small caption. It has a close (×) button,
  and stays while the mouse rests on it.
- Say or type "close the message" (also "dismiss", "close the toast", "hide
  the message") to close it early.
- Settings > Captions:
  - **Where they show:** near the bottom of the screen (the default), or next
    to Claude's work: just below the spot it last clicked or drew on in the
    last 20 seconds, else by the pointer.
  - **Text size:** Normal, Large or Larger. **Text color:** White, Yellow,
    Orange, Green or Blue. Say or type "make the captions bigger", "smaller
    captions" or "make the captions yellow". A bare "make the text bigger" is
    left to Claude, since it most likely means the page in front.
  - How long they stay in each mode. Do: 1 second. Teach: 5 seconds. Ask: 3
    seconds. Each can be set from 0.5 to 5 seconds; Teach and Ask can also
    stay "until the next caption". Replies are always kept in the bar.

## Drawings

- Claude can circle, box, highlight, underline, point with an arrow, label,
  and put numbered badges (1, 2, 3) on steps.
- Each drawing has a small × at its top right that removes it. Say or type
  "clear the drawings" to remove them all.
- Settings > Appearance: the drawing color used when Claude picks none, how
  long drawings stay (5, 10, 20 or 30 seconds, or until cleared), and the
  glow ring that follows Claude's pointer while it works.

## Teach mode follows along

- After each step, Claudive watches the screen on this PC, at no cost, once a
  second. When you have worked on the step (real mouse or key input and a
  visible change) and paused for about 1.5 seconds, it asks Claude to look.
- If the step is done or about 70% done, Claude gives the next step on its
  own. If you have barely started, Claude answers "WAIT" and nothing is shown.
- Checks are at least 5 seconds apart, stop after 10 quiet minutes, and are
  capped at 40 per lesson. Each check is one Claude turn with a screenshot.
- Say or type "stop" (or press Esc twice, or the hotkey) to end the lesson.
  You can still say "what's next" at any time.
- Settings > How Claude works: "In Teach mode, watch my progress and give the
  next step on its own" (on by default).

## Personalization

- Settings > Personalization picks the avatar shown in the floating orb:
  Claudive (the default) or one of the 64 heroes of the Amaze game.
- Style: 2D or 3D. Claudive in 2D is the usual orange mark; Claudive in 3D is
  a glossy ball with raised chevrons, lit like the heroes.
- Facing (3D only): a slider from Left through Front to Right, in five steps.
  Front is the default. Each 3D avatar was drawn at all five angles.
- Floating animation (off by default): the avatar floats a few pixels up and
  down. The status ring around it stays still.
- The heroes come from Amaze, a game by the same author. Their pictures were
  drawn by the game's own 2D and 3D code and saved into
  src/Claudive.App/Avatars (160 x 160 PNG, built into the app; 2D once, 3D at
  five angles), so every copy of Claudive has all of them.

## For everyone

Every feature and every avatar is open to every user. Nothing is locked
behind a plan, a key or a setting. Each person uses Claudive with their own
Claude sign-in on their own PC.

## Brain (Settings)

The page that was called "Claude" is now **Brain**.

- **Claude account:** a green dot with the plan and email when connected, and
  **Switch account** and **Sign out** buttons. Sign out asks once, inside the
  row. When not connected: **Sign in**, then "Waiting for you to sign in" until
  the browser sign-in is done. These act at once, not on Save.
- **Model:** Sonnet 5.6 (recommended), Opus 5.6, Haiku 5.5, or Other for any
  name the `claude` program accepts.
- **Action speed:** Deliberate, Balanced or Fast (the default). It sets the
  pointer speed, the typing pace, the screenshot size (1600, 1280 or 960 px on
  the longest edge) and how long Claudive waits for the screen to settle. It
  replaces the old Screenshot size and Cursor glide time settings; a saved
  screenshot size becomes the nearest speed.
- Sending a screenshot with each request and opening apps at once are always
  on, so they no longer have switches.

## Faster voice

- **Start while I speak:** at each short pause (about 0.3 s), Claudive reads
  the words so far. A plain "open" for a well-known app (Notepad, Calculator,
  Settings, Chrome and the rest of the built-in list) starts at once, about
  0.4 s before the final words are ready (voice test, Moonshine model). When
  the final words ask for the same app, it is not opened twice. When they ask
  for more, Claude is told the app is already open. Guessed app names, Ask and
  Teach mode, dictation and push-to-talk wait for the final words.
- **Cut in:** while Claudive reads a reply aloud, the wake phrase, "stop",
  "be quiet" or a yes or no to a waiting question stops the voice and is acted
  on. Holding the talk key also stops it. Other talk, and Claudive's own voice
  heard back through the speakers, is ignored. The voice test feeds the voice
  and the user apart; in a real room they mix, which was not tested.
- **Settings > Voice:** a live level bar under the microphone ("It hears
  you"), the reply voice from the voices installed in Windows with a Test
  button, and a reading speed (Slower, Normal, Faster).

## Watching the screen

- After each act call, Claude gets a "Changes:" line: windows that opened or
  closed, the window in front, and where the screen changed.
- **wait** tool: Claude asks Claudive to wait on the PC until the screen
  settles, an area changes, some text shows or goes away, or a window opens or
  closes. Claude is called back only when it happens, or after up to 60
  seconds. Text is read from the window's controls and window titles, not from
  pixels, so text drawn inside pictures is not seen.
- **watch** tool: "tell me when the download finishes". Claudive watches in the
  background after the turn ends, for up to 60 minutes, and shows and reads the
  message when it happens. "Stop", Esc twice or the Stop button ends it.
- When an app opens behind other windows (Windows Settings often does), the
  open step brings it to the front, and a page that opens inside the window
  already in front counts as opened at once.
- Timed with real Claude (Sonnet 5.5, one run each, so treat these as rough):
  "Open Settings, go to Display, tell me my resolution" went from 12.0 s and 5
  Claude calls to 5.1 s and 2 calls; "go to About, tell me the device name"
  from 8.7 s and 3 calls to 4.6 s and 2 calls.

## Installer

`installer\build.ps1` makes `installer\output\Claudive-Setup-<version>.exe`, a
single file to give to people who don't code. It needs Inno Setup 6 on the
build PC.

- The app is built self-contained, so the target PC needs no .NET.
- The Moonshine speech model is included. No source code is shipped.
- It installs for the current user only, with no administrator prompt.
- If Claude Code is missing, setup offers to install it from claude.ai.
- Uninstall from Windows Settings > Apps. It offers to keep or remove the
  settings in `%LOCALAPPDATA%\Claudive`.
- The installer is not code-signed, so Windows SmartScreen asks first:
  More info > Run anyway.

## Wake window

In wake-word mode, "Hey Claude" (or any wake phrase) wakes Claudive. It then
keeps listening without the wake phrase for a while: 2 minutes by default,
1 to 30 minutes in Settings > Voice > Stay awake for. Each request, and each
reply from Claude, starts the time again. Say "go to sleep" or "that's all"
to stop sooner. "Stop listening" still turns the voice off.

## Shortcuts

Settings > Voice shows each shortcut as keys. Click the box and press the
keys, or use the keyboard button to pick them on an on-screen keyboard.

- Keys held together make one shortcut, such as `Ctrl + Alt + Space`.
- "+ Or" adds another key or keys that do the same, such as
  `Left Shift or Right Shift`. The × next to a choice removes it.
- Click "and" or "or" between keys to swap it: "Left Shift and Right Shift"
  (held together) becomes "Left Shift or Right Shift" (either one).
- The reset button puts the default shortcut back.
- Left and right Shift, Ctrl, Alt and Win are told apart.
- A typing key alone (a letter, Space, Enter) is refused, since it would stop
  working in other apps.
- Push to talk on a Shift key starts after a short hold (a quarter second)
  with no other key pressed, so typing capitals never opens the mic.
- Changes apply as soon as Settings is saved.

## Messages in your voice

Messages, chats, emails and posts are written as you, to the person reading
them. "Text Alma she won 20 ringgit" is sent as "You won 20 ringgit!", and
"tell Sam I'll be late" as "I'll be late." Say "exactly" or "word for word"
to send your words unchanged. The confirm question before sending shows the
final text, so it can still be denied.

## About you, Custom Instructions, Tasks and memory

**About you** (Settings > Personalization): name, email sign-off and "How I write". Claude
uses them when it writes messages and emails for you.

**Custom Instructions** (Settings > Brain): things Claude should always do, one per line.
The safety rules still come first.

**Tasks** (Settings > Brain; were "Routines"). A task is a saved follow-up with one contact:

- Name, voice triggers, platform (WhatsApp, Telegram, Gmail, Outlook, other), contact,
  "Send from" account for email, why, and a short dated brief of what happened so far.
- Say "create a task …" while Claude helps you, and it fills these in from the conversation
  and the screen. Edit, turn off, run or delete a task in Settings.
- Say a trigger to run it. Claude opens the platform, stops and asks you to sign in if it is
  signed out, finds the contact, reads the recent messages on screen, writes the follow-up in
  your voice and asks before sending. For email it opens Chrome as the profile signed in with
  the "Send from" address and checks the sender before it asks. After sending it adds a line
  to the brief.
- Triggers match loosely, so a misheard word ("tabi" for "Tabby") still counts. When two
  tasks are about as close, or the request says more than the trigger, it goes to Claude.
- Tasks that are off do not trigger and are not sent to Claude.
- Old routines move into tasks the first time this version starts, and the plain
  `routines.json` is then removed.

**Memory.** Each new conversation (after the follow-up window ends) starts with what was
asked, done and said in the last 14 days, up to about 4,000 characters. Clear it in
Settings > Brain.

**Encryption and its limits.** Tasks, memory and About you are stored encrypted with Windows
DPAPI, tied to your Windows account plus a key of Claudive's. Other Windows users, other PCs
and tools that read files as plain text cannot read them. A program that runs as your own
Windows user and calls the same Windows API with the same key could read them. DPAPI does not
stop that. Memory keeps requests, replies and the steps taken, not Claude's private reasoning,
which the claude program does not hand out. Claude reads only what is on screen; older
messages need scrolling, which takes more steps.

## Blocked apps and the activity log

**Blocked apps** (Settings > Safety) are chips with an × to remove each one. Type a name and press
**Add app**, or pick one of the apps open now. A name matches any program whose name contains it.

**Activity log.** Each step Claude takes is one line of text in `logs\actions-yyyymmdd.log`, one
file a day. No pictures or sound are kept.

- **Keep the log for** 30 days, 90 days (default), 1 year or Forever. Older day files are deleted
  when Claudive starts and after Settings is saved.
- **Recent actions** is closed at first. Click it to see today's steps, newest first.
- **Download as CSV** saves Today, the last 7 days, the last 30 days, or everything kept, with
  Date, Time and Action columns. Text that starts like a spreadsheet formula gets a leading `'` so
  Excel shows it as text. The log and the CSV are plain text, not encrypted.
- **Open log folder** opens the folder in File Explorer.

## Camera

Claudive has its own floating camera window, so the Windows Camera app is not needed.

| Say (or type) | What happens |
|---|---|
| "What am I holding?", "Look at this, I'm holding…", "Can you see me?" | The camera opens if it is off. After about a second for light and focus, one still picture goes to Claude with the request. |
| "Open the camera" / "Turn on the webcam" | The window opens. The camera turns off after 1 minute unused (Settings: 30 s, 1 min, 5 min). |
| "Keep the camera on" | The camera stays on until it is turned off. |
| "Hide the camera" / "Show the camera" | The window hides or comes back; the camera stays on. |
| "Turn off the camera" / "Close the camera" | The camera stops. |

- The camera button next to the mic offers the same choices. It shows Off, On or Kept on.
- While the camera is on, short questions like "what is this?" go to the camera. With it off,
  they are about the screen.
- Everyday wording works: "Perfect, close the camera", "can you turn the webcam off please" and
  "okay, hide the camera window" are done at once, with no Claude step. Longer requests go to
  Claude, which runs the camera through its `camera` tool (look, off, hide, show, on, keep on).
- Claude gets still pictures, never video: the `claude` program takes pictures, not a stream.
  Claude can turn the camera on only when your own request asks for the camera, for you to be
  seen, or for what you hold.
- The window never shows in Claude's screen pictures. In your own recordings and screenshots it
  follows Settings > Appearance (see below). It shows a mirror view by default; Claude gets the
  real view.
- Pictures stay in memory only. The log notes "camera: picture sent" and the size, nothing more.
- Stop, Esc twice and closing Claudive turn the camera off.
- Settings > Camera (after Voice):
  - **Camera**: every camera Windows finds is listed; two of the same model get a number.
    "Look again" finds one plugged in later. "Test" shows it live in Settings (the camera
    window turns off for the test, since two views cannot share a camera). A new choice is
    used at once if the camera is on.
  - **Turn off after** (30 s, 1 min, 5 min) and an optional **Camera hotkey** (off by default,
    Ctrl + Alt + C) that turns the camera on, or off when it is on.
  - **Open the camera when I ask** (on): a question about what you hold opens the camera. Off:
    pictures go only while the camera is already on.
  - **Picture size** (Small 512, Medium 768, Large 1024 px wide). Anthropic's vision guide gives
    about width × height ÷ 750 tokens a picture, so Medium is about 440 to 590 tokens.
  - **Show the window**, **Mirror view**, and **Window position: Put it back**.
- It uses Windows' own camera support (`Windows.Media.Capture`), so the app now targets Windows 10
  version 2004 (build 19041) or later. That adds `Microsoft.Windows.SDK.NET.dll` (about 25 MB).
- If Windows blocks it, turn on Settings > Privacy & security > Camera > Let desktop apps access
  your camera.
