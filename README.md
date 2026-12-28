<p align="center">
  <img src="src/DreddZapret/Assets/app.png" width="96" alt="DreddZapret">
</p>

<h1 align="center">DreddZapret</h1>
<p align="center"><b>by PiloTDredd</b></p>
<p align="center">Discord, YouTube и Telegram без танцев с бубном — zapret в одну кнопку</p>

<p align="center">
<a href="https://github.com/PiloTDredd/DreddZapret/releases/latest"><img src="https://img.shields.io/github/v/release/PiloTDredd/DreddZapret?style=flat-square&label=version&color=7c3aed" alt="Version"></a>
<a href="https://github.com/PiloTDredd/DreddZapret/releases"><img src="https://img.shields.io/github/downloads/PiloTDredd/DreddZapret/total?style=flat-square&label=downloads&color=16a34a" alt="Downloads"></a>
<img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?style=flat-square&logo=windows11&logoColor=white" alt="Windows 10 | 11">
<img src="https://img.shields.io/badge/.NET-10-512bd4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 10">
<a href="LICENSE"><img src="https://img.shields.io/github/license/PiloTDredd/DreddZapret?style=flat-square&color=64748b" alt="MIT"></a>
</p>

<p align="center">
<a href="https://github.com/PiloTDredd/DreddZapret/releases/latest/download/DreddZapret.exe"><b>⬇️ Скачать DreddZapret.exe</b></a>
</p>

<p align="center">📺 Есть версия для телевизора — <a href="https://github.com/PiloTDredd/DreddZapretTV"><b>DreddZapret TV</b></a>: YouTube на Android TV и приставках в одну кнопку</p>

<table>
<tr>
<td width="50%"><img src="docs/main.png" alt="Главное окно"><p align="center"><sub>Одна кнопка, живой статус Discord / YouTube и режим для игр</sub></p></td>
<td width="50%"><img src="docs/wizard.png" alt="Первый запуск"><p align="center"><sub>Первый запуск: сам подберёт рабочий вариант</sub></p></td>
</tr>
<tr>
<td width="50%"><img src="docs/settings.png" alt="Настройки"><p align="center"><sub>Проверка DNS, Telegram, настройки и обслуживание в один клик</sub></p></td>
<td width="50%"><img src="docs/diagnostics.png" alt="Диагностика"><p align="center"><sub>Диагностика: подмена DNS, антивирус, другие программы — и починит</sub></p></td>
</tr>
</table>

---

**DreddZapret** — удобная оболочка для [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) от Flowseal.
Никаких батников и консоли: скачал, нажал «Подобрать и включить» — Discord и YouTube работают.

**Бесплатно навсегда** — без подписок, пробных периодов и рекламы. Открытый код, exe собирается из исходников на GitHub. Это не VPN: трафик никуда не уходит, всё работает на твоём компьютере.

Это не форк: программа сама скачивает свежий релиз zapret с GitHub и работает поверх него, так что все обновления движка ты получаешь в один клик.

## Возможности

- **⚡ Автоподбор** — начинает со стратегий, которые уже работали, и останавливается на первой, с которой Discord и YouTube открылись дважды подряд. Хочешь самую лучшую — «Проверить все и найти лучшую».
- **Мастер первого запуска** — «Настроим за пару минут»: подбор, включение и автозапуск за одно нажатие.
- **✈️ Telegram без VPN** — один переключатель: программа скачает [TG WS Proxy](https://github.com/Flowseal/tg-ws-proxy) от Flowseal, запустит его и сама откроет Telegram с готовым прокси.
- **🌐 Проверка DNS** — найдёт, если провайдер подменяет адреса YouTube и Discord (тогда не помогает ни одна стратегия), и включит зашифрованный DNS одной кнопкой. «Вернуть как было» — тоже одной.
- **🎮 Игры** — переключатель «Обход для игр» на главном экране: Call of Duty, Escape from Tarkov, Apex Legends и другие.
- **Живой статус** — плашки Discord и YouTube: зелёная — работает, красная — нет. Подробности по каждому адресу — при наведении.
- **🔧 Самолечение** — раз в 10 минут тихо проверяет связь. Если провайдер что-то поменял, само переключит на рабочую стратегию, а если не вышло — вернёт как было и пришлёт уведомление. Во время игры на весь экран ничего не трогает. Можно выключить.
- **Диагностика** — найдёт включённый VPN, GoodbyeDPI и другие программы обхода (Zapret-Zen, UnblockPro…), старые копии zapret, сломанный IPv6, Adguard, Killer, системный прокси и другое. Если антивирус повредил файлы zapret — предложит переустановить. Что можно — чинит кнопкой.
- **Скопировать отчёт** — вся информация для поддержки в буфер обмена (имя пользователя вырезается). Просто вставь в чат.
- **Запуск вместе с Windows** — ставит службу, обход работает даже без открытого окна.
- **Трей** — вкл/выкл, смена стратегии, проверка связи, очистка кэша Discord.
- **Обновления** — программы, движка zapret и TG WS Proxy. Настройки и твои списки сохраняются, список IP освежается сам раз в неделю. Новые версии проверяются при запуске и раз в сутки.
- **Подсказки везде** — у каждой настройки кружок «?» с объяснением простыми словами.

## Как пользоваться

1. Скачай [`DreddZapret.exe`](https://github.com/PiloTDredd/DreddZapret/releases/latest/download/DreddZapret.exe) и положи в отдельную папку, например `C:\DreddZapret`.
2. Запусти и разреши права администратора (они нужны драйверу WinDivert).
3. Нажми **«Подобрать и включить»** и подожди до 4 минут.

> **Выключи VPN перед автоподбором.** Пока VPN включён, трафик идёт через него, и проверка показывает неверный результат. Программа сама предупредит, если увидит VPN.

Рядом с программой появятся папка `zapret` (движок) и файл настроек `dreddzapret.json`, а если включишь Telegram — папка `tgws`. Программа портативная: в систему ставится только служба (если включён автозапуск) и ярлык в «Пуске».

**Telegram:** включи переключатель «Telegram без VPN» — Telegram Desktop откроется сам, останется нажать «Подключить прокси». Это нужно один раз.

## Частые вопросы

**Это правда бесплатно? На сколько дней?** Навсегда. Никаких подписок, пробных периодов и рекламы. Есть кнопка «На кофе» — это добровольно.

**Это вирус / майнер / украдёт Steam?** Нет. Код открыт, а exe собирает GitHub Actions прямо из исходников. Кнопка «Проверка на вирусы» в программе открывает VirusTotal ровно для твоего файла. Вирусы обычно прилетают с поддельных сайтов и «сборок»: качай только со [страницы релизов](https://github.com/PiloTDredd/DreddZapret/releases).

**Антивирус ругается.** zapret работает с сетевыми пакетами через драйвер WinDivert, и некоторые антивирусы считают это подозрительным. Это ложное срабатывание, подробнее в [README zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube). То же бывает с TG WS Proxy: он собран на Python. Если антивирус что-то удалил, диагностика это покажет. Добавь папку программы в исключения.

**Windows пишет «Система Windows защитила ваш компьютер».** У программы нет платной подписи. Нажми «Подробнее» → «Выполнить в любом случае». Сверить файл можно по `SHA256.txt` в релизе.

**Чем это отличается от zapret от Flowseal?** Движок тот же самый: программа сама скачивает свежий [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube). DreddZapret — оболочка вместо батников и консоли: сама подбирает стратегию, показывает, что работает, следит за связью и чинит типичные конфликты.

**Это VPN?** Нет. VPN гонит трафик через чужой сервер. zapret ничего никуда не отправляет: он меняет «упаковку» твоих же пакетов, чтобы фильтр провайдера их не узнал. Поэтому скорость и пинг остаются твоими.

**Я свернул окно, и программа пропала.** Она в трее: справа внизу, у часов. Если значка не видно, нажми стрелку `^`. Можно и просто запустить DreddZapret ещё раз (ярлык есть в «Пуске»): откроется уже работающее окно.

**Как удалить?** «Обслуживание» → «Удалить программу». Удалятся службы, автозапуск, Telegram-прокси, ярлыки и файлы программы, а DNS и IPv6 вернутся как были, если программа их меняла. Другие файлы в папке не тронутся.

**Не работают Twitter / ChatGPT / другие сайты.** Программа заточена под Discord, YouTube и Telegram. Многие нейросети блокируют пользователей из РФ сами, по IP, и zapret тут не поможет.

**Есть для Mac / Android / телевизора / роутера?** Версия для macOS в работе. На Android и Android TV есть готовый [ByeByeDPI](https://github.com/romanvht/ByeByeDPI). Для роутера на OpenWrt — оригинальный [zapret](https://github.com/bol-van/zapret).

## Сборка из исходников

Нужен [.NET SDK 10](https://dotnet.microsoft.com/download).

```powershell
dotnet publish src\DreddZapret\DreddZapret.csproj -c Release -o publish
```

Получится один `publish\DreddZapret.exe` (~72 МБ, .NET внутри). Иконка пересобирается скриптом `tools\make-icon.ps1`.

Релиз: `git tag v1.0.1 && git push origin v1.0.1` — GitHub Actions соберёт exe и выложит его в Releases (заметки к версии берутся из `docs/releases/v1.0.1.md`).

## ❤ Поддержать

Программа бесплатная. Если она тебе помогла — можно [закинуть на кофе](https://pay.cloudtips.ru/p/129557e1) ☕

## Благодарности

- [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) — стратегии и сборка zapret для Windows (MIT)
- [bol-van/zapret](https://github.com/bol-van/zapret) — сам движок обхода DPI (MIT)
- [Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy) — прокси для Telegram (MIT)
- [WinDivert](https://reqrypt.org/windivert.html) — перехват пакетов в Windows

## Лицензия

[MIT](LICENSE) © PiloTDredd
