# Zapret Manager

Приложение для Windows 10/11, которое включает обход блокировок **YouTube, Discord, Twitch** и других сайтов: переключает DNS на шифрованный (DoH), запускает службу обхода DPI [zapret](https://github.com/bol-van/zapret) и автоматически подбирает рабочую стратегию.

Вся программа поставляется **одним файлом** `ZapretManager.exe` (~65 МБ): среда .NET и движок zapret уже встроены, рядом ничего не нужно, устанавливать .NET не требуется.

![Главная](docs/screenshots/home.png)

## Возможности

- **Шифрованный DNS (DoH)** — Cloudflare `1.1.1.1` и Google `8.8.8.8` с шаблонами `https://cloudflare-dns.com/dns-query` и `https://dns.google/dns-query` и автоповышением до HTTPS. Провайдер не видит DNS-запросы и не подменяет ответы. Исходные настройки DNS адаптера сохраняются и восстанавливаются при выключении.
- **Обход DPI** — служба Windows `zapret` (`winws2.exe` + WinDivert) с автозапуском: маскирует TLS/QUIC-пакеты к заблокированным сайтам для всех браузеров и приложений компьютера.
- **Автоподбор стратегии** — перебор всех 24 стратегий из комплекта с проверкой ключевых сервисов (YouTube, YouTube CDN, Discord, Discord Gateway и др.) и выбор лучшей по взвешенной оценке.
- **Диагностика** — 9 проверок: YouTube, YouTube CDN, Discord, Discord Gateway, Google, Twitch, Steam, Rutube, Яндекс.
- **Автозапуск** — после перезагрузки Windows ничего нажимать не нужно.
- **Русскоязычный интерфейс** (WPF) и режим командной строки.
- **Один exe** — `ZapretManager.exe` можно скопировать в любую папку или на другой компьютер с Windows 10/11 x64.

| Проверка связи | Стратегии |
|---|---|
| ![Проверка связи](docs/screenshots/diagnostics.png) | ![Стратегии](docs/screenshots/strategies.png) |

![Настройки](docs/screenshots/settings.png)

## Скачать и запуск

1. Скачайте `ZapretManager.exe` из раздела **[Releases](https://github.com/ategaj/zapret-manager/releases/latest)** ([прямая ссылка на последнюю версию](https://github.com/ategaj/zapret-manager/releases/latest/download/ZapretManager.exe)) или соберите сами — см. ниже.
2. Запустите файл — Windows запросит права администратора, нажмите «Да» (без этого нельзя менять DNS и управлять службой).
3. На главной странице нажмите **«Включить обход»**.

При первом запуске программа может открываться на пару секунд дольше: одиночный exe распаковывает свои внутренние файлы во временную папку, а движок zapret — в `C:\ProgramData\ZapretManager`.

### Разделы приложения

- **Главная** — большая кнопка «Включить обход» / «Выключить обход», карточки состояния службы, DNS и автозапуска, быстрые действия.
  - Если рабочая стратегия уже найдена ранее, при включении она просто запускается (быстро). Если нет — запускается автоподбор.
  - «Выключить обход» останавливает службу, снимает автозапуск и возвращает DNS к исходным настройкам.
- **Проверка связи** — доступность сервисов; если что-то не работает, подсказывает, что нажать.
- **Стратегии** — список всех 24 стратегий, «Подобрать автоматически», применение выбранной (двойной клик или кнопка), результаты проверки и скорость отклика.
- **Настройки** — состояние DNS, дополнительные домены (`list-general-user.txt`), переустановка службы, полное удаление компонентов, журнал работы.

## Командная строка

```
ZapretManager.exe --cli <команда>
```

| Команда | Действие |
|---|---|
| `status` | состояние службы, DNS и стратегии |
| `enable` | включить обход (при необходимости — с автоподбором) |
| `disable` | выключить обход и вернуть DNS |
| `diagnose` | проверить доступность сервисов |
| `autotest` | перебрать все стратегии и выбрать лучшую |
| `apply "<имя>"` | применить стратегию, например `apply "general (ALT14)"` |
| `strategies` | список стратегий |
| `dump-args "<имя>"` | показать аргументы запуска `winws2` для стратегии |
| `uninstall` | удалить службу, движок и вернуть DNS |

Результат последней CLI-команды дублируется в `C:\ProgramData\ZapretManager\cli-last.txt`. Коды возврата: `0` — успех, `1` — проверки не пройдены, `2` — ошибка операции, `3` — отмена.

## Как это работает

1. **DNS.** `DnsManager` настраивает DoH-шаблоны для `1.1.1.1` и `8.8.8.8` (`Set-DnsClientDohServerAddress`, `AutoUpgrade = true`) и прописывает их активным адаптерам с IPv4-шлюзом. Перед первым изменением исходные DNS-серверы адаптеров сохраняются в `state.json`.
2. **Движок.** Комплект zapret (`winws2.exe`, `WinDivert`, `service.bat`, стратегии `general*.bat`, списки и lua-скрипты) встроен в exe как zip-ресурс. При необходимости он распаковывается в `C:\ProgramData\ZapretManager\bundle\engine` и копируется в `C:\ProgramData\ZapretManager\engine`.
3. **Служба.** `ServiceManager` разбирает выбранный `.bat` стратегии (как это делает `service.bat` комплекта) и регистрирует службу Windows `zapret` с автозапуском, запускающей `winws2.exe` с нужными аргументами.
4. **Автоподбор.** `StrategyTester` по очереди запускает каждую стратегию, проверяет ключевые сервисы и выбирает лучшую; итог сохраняется в `state.json` вместе с отчётом в `logs\autotest_*.txt`.

### Где что хранится

| Путь | Назначение |
|---|---|
| `C:\ProgramData\ZapretManager\engine\` | установленная копия движка (её использует служба) |
| `C:\ProgramData\ZapretManager\bundle\` | распакованная копия встроенного движка (кэш) |
| `C:\ProgramData\ZapretManager\state.json` | стратегия и резервная копия DNS |
| `C:\ProgramData\ZapretManager\logs\app.log` | журнал работы |
| `C:\ProgramData\ZapretManager\logs\autotest_*.txt` | отчёты автоподбора |

Служебные файлы создаются автоматически. Если удалить `C:\ProgramData\ZapretManager` целиком, программа при следующем запуске создаст всё заново.

## Сборка из исходников

Требования: Windows x64 и [.NET SDK](https://dotnet.microsoft.com/download) 8.0 или новее (проект собран на SDK 11.0.101, целевая платформа — `net8.0-windows`). Внешних NuGet-пакетов нет.

```powershell
git clone https://github.com/ategaj/zapret-manager.git zapret-manager
cd zapret-manager
.\build.ps1
```

Скрипт выполняет `dotnet build -c Release -t:Rebuild` и `dotnet publish -c Release --no-build -o dist`; на выходе — один файл `dist\ZapretManager.exe` (self-contained, single-file, сжатый).

Вручную:

```powershell
cd src\ZapretManager
dotnet build -c Release -t:Rebuild
dotnet publish -c Release --no-build -o ..\..\dist
```

Движок лежит в `src\ZapretManager\Resources\engine.zip` и встраивается в сборку как `EmbeddedResource`. Пересобрать архив из папки комплекта zapret-discord-youtube:

```powershell
.\tools\pack-engine.ps1 -EngineDir "C:\путь\к\zapret-discord-youtube"
```

### Структура репозитория

```
build.ps1                     сборка одиночного exe в dist\
tools\pack-engine.ps1         упаковка папки движка в Resources\engine.zip
docs\screenshots\             скриншоты для README
src\ZapretManager\
  App.xaml, App.xaml.cs       точка входа: GUI или --cli
  MainWindow.xaml(.cs)        интерфейс (WPF)
  CliRunner.cs                команды --cli
  app.manifest                requireAdministrator, DPI-aware
  ZapretManager.csproj        net8.0-windows, WPF, single-file self-contained
  Resources\                  app.ico, logo.png, engine.zip
  Core\
    AppController.cs          сценарии: включить/выключить/автотест/применить/удалить
    AppPaths.cs               пути и константы
    AppState.cs               state.json и сохранение состояния
    BatParser.cs              разбор стратегий *.bat в аргументы winws2
    Diagnostics.cs            проверки доступности сервисов
    DnsManager.cs             DoH, смена и восстановление DNS
    EngineBundle.cs           распаковка встроенного движка
    EngineManager.cs          установка и обновление движка
    Logger.cs                 журнал
    NativeMethods.cs          AttachConsole для CLI
    ProcessRunner.cs          запуск процессов с таймаутом
    ServiceManager.cs         служба zapret, winws2, WinDivert
    StrategyTester.cs         автоподбор стратегий
```

## Ограничения и примечания

- **Twitter/X, Instagram, Facebook, Telegram, Signal, Meduza, BBC** блокируются не по DNS/DPI, а по IP-адресам — обход DPI их не открывает, для них нужен VPN/прокси. YouTube и Discord работают.
- При смене сети (например, на Wi-Fi) нажмите «Выключить обход», а затем «Включить обход» — программа заново применит DNS к активному подключению.
- Антивирусы иногда реагируют на `winws2.exe` / WinDivert — это типично для zapret.
- Полное удаление: «Настройки» → «Удалить все компоненты» (или `--cli uninstall`), после чего останется только удалить сам exe.

## Благодарности

- [zapret](https://github.com/bol-van/zapret) — bol-van
- [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) — Flowseal (комплект стратегий и `service.bat`)
- [WinDivert](https://github.com/basil00/WinDivert) — basil00
