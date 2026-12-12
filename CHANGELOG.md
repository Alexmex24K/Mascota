# Changelog

All notable changes to **DesktopPet** are documented in this file.

## [1.0.4] - 2026-12-05
### Added
- Multi-step Windows desktop AI agent with 22 structured tools and 3 configurable permission tiers (direct, pixel-art confirmation dialog, protected).
- Live SSE streaming responses with `<think>` filtering, monitor-aware JPEG screen vision, global configurable hotkey (`Alt+Space`), Pomodoro/natural-language reminders, and 4 live pixel-art palettes.
- Multi-monitor support with parabolic jump transitions across open monitor edges.
- Dedicated `octopus_music_atlas.png` mirror sprite sheet keeping headphones across all animation states during music playback.
- Automated `DesktopPet.Tests` suite expanded to 82 xUnit tests.

### Fixed
- Resilient LLM routing and automatic fallback on timeout, HTTP 429, or 5xx responses.
- Official JSON web research (DuckDuckGo Instant Answer + Wikipedia) replacing blocked HTML scraping.
- Multi-session SMTC media control with Win32 `VK_MEDIA_*` fallback for browser players.

## [1.0.3] - 2026-10-15
### Added
- Pixel-art UI redesign, live token/model configuration panel, and multi-monitor bubble coordination.

## [1.0.1] - 2026-09-20
### Fixed
- Stability improvements across cursor proximity detection and tray lifecycle.

## [1.0.0] - 2026-09-15
### Added
- Initial release of DesktopPet built with C#, .NET 8, and Avalonia UI 11.
