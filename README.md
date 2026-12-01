# PcOverlay — оверлей FPS / нагрузки / температур

MVP: прозрачное окно поверх всех окон, клики проходят сквозь него. Стек: .NET
10 + WPF, LibreHardwareMonitorLib 0.9.6 (датчики), PresentMon (FPS через ETW).

```
FPS   144  1% 98  6.9ms  game
CPU    23%  61°C  45W  5.10GHz
GPU    97%  72°C  80W  2.90GHz  VRAM 6.1G
RAM  21.4/63.6 GB
```

## 1. Что установить (один раз)

1. **.NET 10 SDK**: https://dotnet.microsoft.com/download
2. **PawnIO**: драйвер, через который LibreHardwareMonitor 0.9.6 читает
   температуру и мощность CPU (раньше для этого использовался WinRing0).
   Установщик: https://github.com/namazso/PawnIO.Setup/releases Без PawnIO в
   оверлее будет `CPU --°C` и подсказка про драйвер.
3. **PresentMon (консольная версия)**:
   https://github.com/GameTechDev/PresentMon/releases Скачайте
   `PresentMon-2.x.x-x64.exe` (не путать с Capture Application/Service) и
   положите в `tools\`.

## 2. Сборка и запуск

Программе нужны права администратора (это требование и PawnIO, и ETW), поэтому
терминал **запускайте от имени администратора**.

```powershell
cd PcOverlay
dotnet build -c Release
.\bin\Release\net10.0-windows\PcOverlay.exe
```

NuGet-зависимости восстанавливаются автоматически при `dotnet build`. Можно
также выполнить только их установку командой `dotnet restore`. PawnIO и
PresentMon остаются отдельными внешними зависимостями (см. раздел 1).

В Visual Studio / Rider: откройте `PcOverlay.csproj`, IDE тоже должна быть
запущена от администратора. Восстановление NuGet-пакетов IDE выполняет
автоматически.

На GitHub сборка и восстановление зависимостей запускаются автоматически для
`main` и pull request через GitHub Actions (`.github/workflows/build.yml`).

## 3. Горячие клавиши

| Клавиши        | Действие                                            |
| -------------- | --------------------------------------------------- |
| Ctrl+Shift+F10 | Показать / скрыть оверлей                           |
| Ctrl+Shift+F11 | Перенести в другой угол (сохраняется в config.json) |
| Ctrl+Shift+F12 | Выход                                               |

## 4. Чек-лист проверки

1. После запуска в левом верхнем углу появилась плашка, а клики сквозь неё
   попадают в окно под ней.
2. Строки CPU/GPU/RAM обновляются раз в секунду.
3. Рядом с exe появились `sensors.txt` (все найденные датчики) и `log.txt`.
4. Запустите игру в режиме **«Оконный без рамки»** (Borderless): строка FPS
   показывает число кадров и имя процесса. На рабочем столе FPS показывается для
   активного окна (например браузера).
5. Ctrl+Shift+F12 закрывает программу, а `PresentMon` пропадает из диспетчера
   задач.

Если что-то показывает `n/a` или `--`, пришлите `sensors.txt` и `log.txt`.

## 5. Особенности Ryzen AI Max+ 395 (Strix Halo)

- **CPU**: температура берётся из датчика `Core (Tctl/Tdie)`, мощность из
  `Package`. Поддержку Zen 5 / Strix Halo в LHM 0.9.6 я не проверял на реальном
  железе. Если датчик называется по-другому, смотрите sensors.txt и раздел 6.
- **GPU (Radeon 8060S, встроенная)**: часть датчиков через AMD ADL может
  отсутствовать (особенно температура и мощность). Тогда загрузка берётся из
  `D3D 3D` (это счётчик Windows), а температура выводится как `--°C`. У APU
  температура GPU обычно близка к Tctl.
- **RAM**: память общая. Объём, который в BIOS/Adrenalin отдан под VRAM, в
  строке RAM не учитывается.

## 6. Настройка (config.json рядом с exe)

Файл создаётся при первом запуске. Изменения применяются после перезапуска
программы.

```jsonc
{
  "Corner": "TopLeft", // TopLeft | TopRight | BottomRight | BottomLeft
  "FontSize": 15,
  "BackgroundOpacity": 0.55,
  "SensorIntervalMs": 1000,
  "TempWarn": 80,
  "TempCrit": 90,
  "PresentMonPath": null, // путь к exe, если он лежит не в tools\
  "SensorOverrides": {
    // идентификаторы из sensors.txt
    "GpuTemp": "/gpu-amd/0/temperature/0",
  },
}
```

Ключи SensorOverrides: CpuLoad, CpuTemp, CpuPower, CpuClock, GpuLoad, GpuTemp,
GpuPower, GpuClock, GpuMem, RamUsed, RamAvailable.

## Ограничения MVP

- В **эксклюзивном полноэкранном** режиме окно-оверлей не видно (так устроена
  Windows). Используйте Borderless. Вывод через RTSS можно добавить следующим
  шагом.
- Оверлей показывается только на основном мониторе.
- Отдельного окна настроек пока нет, только config.json.

## Структура

```
src/Program.cs              точка входа, один экземпляр, лог
src/OverlayWindow.cs        прозрачное окно, отрисовка, горячие клавиши
src/HardwareMonitor.cs      LibreHardwareMonitor: выбор датчиков, дамп в sensors.txt
src/PresentMonFpsSource.cs  запуск PresentMon, разбор CSV, FPS / 1% low / frametime
src/OverlayConfig.cs        config.json
src/Native.cs               Win32 P/Invoke (стили окна, хоткеи, job object)
```
