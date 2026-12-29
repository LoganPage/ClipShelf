# ClipShelf Windows motion system

This document describes the internal motion contract. It is not a promise of a
fixed frame rate: all trajectories use actual elapsed time, and rendering
callback count is never treated as the display refresh rate.

## Layers

- `MotionTokens` contains semantic profiles for hover, press, selection,
  indicators, overlays, sheets, previews, list layout, insertion, removal and
  direct-manipulation release. UI code selects intent instead of inventing a
  duration or easing curve.
- `MotionValue` owns one scalar spring state. Retargeting preserves its current
  presented value and velocity; long dispatcher gaps are bounded and converge
  safely.
- `MotionDriver` is the single WPF render-loop owner. A channel is identified by
  dependency-object owner and semantic name. There is at most one source for a
  property, and channels are cancellable, redirectable and removed when their
  owner unloads or becomes invisible.
- `PressableMotion` adds pointer and keyboard feedback without replacing button
  commands, hit testing, focus visuals, tooltips or automation names.
- `VisibleRowLayoutTransition` captures only realized `ListBoxItem` containers.
  Stable record IDs provide FLIP offsets; it never enumerates or generates the
  whole history visual tree. Visible deletion snapshots are in-memory only and
  are released after their exit finishes.

`FrameClock` supplies elapsed time to every render loop (the driver, list and
settings wheel motion, drag auto-scroll). It steps by WPF's estimated
presentation time (`RenderingEventArgs.RenderingTime`), so presented frames are
evenly spaced even when dispatcher work delays a callback; callback time is used
only for the first frame and for gaps over 250 ms.

`WheelScrollMotion` reuses `MotionValue`, but the existing wheel target,
diagnostics and response presets remain authoritative. A packet that starts or
outpaces the motion launches it at 0.6 of the critically damped ease-out speed
(`DefaultLaunchRatio`), so a 48 DIP notch moves about 26% in the first 60 Hz
frame instead of 8% and settles in about 267 ms instead of 367 ms. The launch
only ever raises speed toward the target: it never changes the landing offset,
never overshoots and never brakes a running gesture. Motion settles once the
remainder is under 0.15 DIP. Trackpad and scrollbar
dragging stay native. Selection dragging remains direct and has no fabricated
inertia because WPF does not provide a trustworthy release velocity for that
gesture.

Settings and preview sheets are composed from one `BitmapCache` only while they
open or close (`TransitionCache`). The cache is released when the owner's last
channel finishes, so scrolling, editing and text inside a settled sheet always
render live. Theme transitions animate one channel per surface brush, so each
brush changes once per frame.

## Lifecycle and accessibility

Every temporary owner cancels its channels on unload/close. Main-window quit
cancels the driver globally after preview cleanup. Settings and preview exits
remain visible until their visual exit completes, and a new open request
reverses the same live channels rather than creating another storyboard.

`MotionPolicy` disables spatial motion when Windows client-area animation is
off or high contrast is active. Controls still expose static selected, pressed,
focus and automation states; business completion never waits for an invisible
animation.

## Diagnostic switches

- `--motion-micro=off`
- `--motion-indicator=off`
- `--motion-overlay=off`
- `--motion-list=off`
- `--motion-direct=off`
- `--motion=off` (all domains)
- `--wheel=classic` (wheel spring from rest, as before the launch curve);
  the panel layout uses it by default, `--wheel-launch=0.6` brings the launch curve back
- `--wheel-launch=<0..1>` (launch ratio; 0 equals classic). The 1.4.7
  `--wheel=snappy|balanced|soft` presets keep the classic shape they were
  specified with unless `--wheel-launch` is also given.

The switches are runtime diagnostics only and do not change persisted settings
or history formats.

## Motion sets

A normal launch uses the "bold" set. `--motion-profile=shipped` (the motion up to
1.6.0) or `=fluid` selects another one. Test runs without `--lab` keep the classic
window and motion they were written for (`RuntimeFeatureSwitches.ClassicFixture`);
add `--lab` to run a suite on the panel layout.

- High-frequency feedback (hover, selection fade) stays critically damped.
  Only spatial roles (press release, toggle knob, pin, preview, inserted rows)
  get a small overshoot. Exits are faster than entrances.
- Rows entering together are staggered by 16 ms each, at most 128 ms in all.
  `MotionDriver.Animate(delay:)` holds the start value; a new target drops the
  wait.
- Removed rows slide sideways, the selected row's accent bar grows, and the
  toast lifts in and fades out. The shipped toast still switches at once.
- The edge-docked window slide, theme transition and wheel physics are shared by
  all sets. Settings content is not animated piece by piece, because that would
  re-rasterize the sheet's transition bitmap on every frame.
- A third set, "bold", is the released one. Settings push in as a full
  page while the shelf recedes, the preview card grows out of the selected row
  and returns to it, a type filter change pages the list in the indicator's
  direction, deleted rows leave across their full width, and presses, toggles
  and staggering (40 ms a row, at most 320 ms) are larger. The preview window
  itself still opens at once; only the card inside it moves.
- The lab panel switches between the three sets and slows motion to 0.5x or 0.2x.
  `MotionDemoWindow` plays each interaction with the app's own motion code on
  in-memory samples. `--lab --motion-demo` opens the demo at launch.

`--motion-demo-test <dir>` checks the isolation, the settling times and every
scene. Run it through `tests/run-isolated-windows-tests.py`.

## Panel layout

`MainWindow.PanelLayout.cs` rearranges the main window into a 400 x 560 panel with
44 DIP one-line rows and a footer for the selection actions. `RowHeight` and the
`HistoryRowHeight` resource must stay equal: scrolling, paging and drag selection
are computed from it. `--layout=classic` brings the earlier window back;
`--lab --no-lab-window` starts the dev build without the lab panel.

`PanelMotion` covers what only this layout has: row actions slide in over the time,
footer buttons rise one after another, and rows arrive in turn when the window opens.

## Adding motion

1. Choose an existing semantic token. Add a token only when the interaction has
   a genuinely different physical role.
2. Animate transform or opacity where possible; do not animate list height,
   margin, text layout or other properties that cause full-tree measure work.
3. Use a stable owner/channel pair, apply the current presented value, and
   cancel on unload or close.
4. Provide a static reduced-motion/high-contrast result and preserve keyboard,
   focus and automation behavior.
5. Add elapsed-time, interruption and cleanup regression coverage. Visual feel
   still requires an isolated manual run; unit tests are not FPS evidence.

## Reference boundary

The TieZ clipboard project was inspected only for general interaction ideas such
as shared indicators, grouped presence changes and semantic visual tokens. It is
GPL-3.0 and uses a different React/Tauri stack. No TieZ source code, CSS,
assets, icons, copy or identifiable implementation was copied, translated or
adapted into ClipShelf; this WPF implementation is independent.

## Panel looks

`AppSettings.PanelStyle` is `Quiet`, `Cards` or `Command` (`PanelLook.cs`). `MainWindow.ApplyPanelStyle` switches
between them in the open window: it sets the layout resources, `PanelRowHeight` with the `HistoryRowHeight` resource, and
the matching row template. Rows keep one uniform height within a look, because scrolling, paging and drag selection
are computed from it. Settings use the same colours and open as a category list with one page per category
(`SettingsPanel.Pages.cs`); the classic window keeps its single page. A new settings section must be given a page in
`BuildPages`, which throws otherwise.

The fluid and bold sets never use `TransitionCache`: a cached preview card moved that far kills WPF's render thread on a
composited desktop (`UCEERR_RENDERTHREADFAILURE`, 0x88980406). Check changes to preview or sheet motion with
`python tests/run-composited-preview-test.py <exe> <outdir> --lab`; the isolated runner does not show this failure.
