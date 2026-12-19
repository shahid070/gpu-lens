# Contributing to GPU Lens

Thanks for helping. A few notes keep things smooth.

## Reporting a problem

Open an issue using the **Bug report** template. Useful details:
- your Windows version and your GPUs (Task Manager → Performance)
- what you expected and what you saw
- the files in `%LocalAppData%\GpuLens` (`gpulens.log`, `nvidia.log`, `alerts.log`), if something looks wrong

## Making a change

1. Fork the repo and create a branch.
2. Build with `build-and-run.bat` (or `dotnet build`). The build should have **0 warnings**.
3. Run `run-tests.bat` with GPU Lens running, and include the result in your pull request. If you don't have Ollama or an NVIDIA GPU, say which checks you couldn't run.
4. Keep pull requests focused on one change.

## Style

- C# with nullable reference types on. Keep the existing file layout: data in `Core/`, view models in `Models/`, UI in `MainWindow*`.
- Text in the app should be plain English, sentence case and short. Say what happened and what the user can do.
- Never change or end Windows system processes. Anything a mode changes must be recorded and restored.
- GPU Lens makes no network connections. Please keep it that way.
