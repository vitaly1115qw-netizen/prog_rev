# BUILD_NOTES — сборка AssistantApp из «программа ревизия»

## Среда песочницы (Linux, контейнер пересоздаётся между ходами)
- SDK: /tmp/dotnet (dotnet-sdk-8.0.428-linux-x64). Ставить заново каждый ход:
  curl -sL -o sdk.tar.gz https://builds.dotnet.microsoft.com/dotnet/Sdk/8.0.428/dotnet-sdk-8.0.428-linux-x64.tar.gz
- RAM ~1 ГБ, диск 5 ГБ.

## Конфигурация сборки (в ревизии)
- AssistantApp.csproj (4661 Б, md5 a968598b808263c0a0c6fc85ccb2dfb3):
  условие на 3 нативных пакета (LLamaSharp.Backend.Vulkan.Windows, OpenCvSharp4.runtime.win,
  TorchSharp-cuda-windows): Condition="'$(DisableNativePackages)' != 'true'".
  ВНИМАНИЕ: ранее файл был записан с экранированными кавычками \'$(DisableNativePackages)\'
  — MSB4090. Исправлено 20.12.2026.
- Directory.Build.props (639 Б, md5 242315fcebde880eb6e4fc0bd06710eb):
  DisableNativePackages=true + UseWindowsForms=true (FrameworkReference
  Microsoft.WindowsDesktop.App.WindowsForms из NAudio.WinForms, иначе NETSDK1073)
  + EnableWindowsTargeting=true (сборка net8.0-windows на Linux, иначе NETSDK1100).
- nuget.config: НЕ на Диске, создаётся в песочнице рядом с csproj:
  sources: local-packages + nuget.org (LLamaSharp 0.29.0 есть только в local-packages).

## Команды
- dotnet build -c Release -v q --nologo
- Результат 20.12.2026: 0 ошибок, 129 предупреждений (up from 130 — 1 ушёл с чинкой csproj).

## Статус рефакторинга (фаза 0, аудит)
- Пустых catch: 454 в 83 файлах (макс.: Mind.Cycle.cs 60, Mind.cs 25,
  MainWindowViewModel.cs 22, Mind.Prompt.cs 16, LogService.cs 16).
- Полный список: _audit_empty_catch.json (песочница) — структура {path, count, lines}.
