# Changelog

## 0.3.0
- New look. Each GPU has its own colour (AMD teal, NVIDIA amber), the whole app uses a calmer dark style, and the checkboxes and scrollbars match it.
- A details panel replaces the per-row arrow and cross buttons. Click an app to see what it's doing, a tip, its stats and every action.
- The NVIDIA state is shown honestly: live, asleep, or no data.
- Rows hold still while your pointer is over the list. Numbers are smoothed whole percentages.
- One headline and one tip replace the "What's going on" panel.
- Settings redesigned. The modes are shown as cards that say exactly what each one does and which apps it affects.
- Notices float over the window instead of pushing it down.
- Problems are written to `gpulens.log` instead of being silently ignored.
- Installer with terms of use, Start menu and Desktop shortcuts, optional start with Windows, and a clean uninstall.
- Released as open source under the MIT licence.

## 0.2.3
- Fixed NVIDIA showing 0% while busy after the GPU had slept and woken.
- Added the automatic test suite (`run-tests.bat`).

## 0.2.0
- Background alerts from the tray, with Windows notifications that open the app.
- Gaming, Battery and Normal modes.
- History and reports, including "while I was away" and "on battery".
- Start with Windows.

## 0.1.0
- First version: live GPU usage per app and per GPU. Go to an app's window, choose its GPU, or end it.
