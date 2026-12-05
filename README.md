<p align="center">
  <img src="src/DreddZapret/Assets/app.png" width="96" alt="DreddZapret">
</p>

<h1 align="center">DreddZapret</h1>
<p align="center"><b>by PiloTDredd</b></p>
<p align="center">Discord и YouTube без танцев с бубном — zapret в одну кнопку</p>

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

<table>
<tr>
<td width="50%"><img src="docs/main.png" alt="Главное окно"><p align="center"><sub>Одна кнопка и живой статус Discord / YouTube</sub></p></td>
<td width="50%"><img src="docs/wizard.png" alt="Первый запуск"><p align="center"><sub>Первый запуск: сам подберёт рабочий вариант</sub></p></td>
</tr>
<tr>
<td width="50%"><img src="docs/settings.png" alt="Настройки"><p align="center"><sub>Автозапуск, сторож, отчёт и обслуживание в один клик</sub></p></td>
<td width="50%"><img src="docs/diagnostics.png" alt="Диагностика"><p align="center"><sub>Диагностика: найдёт, что мешает, и починит</sub></p></td>
</tr>
</table>

---

**DreddZapret** — удобная оболочка для [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) от Flowseal.
Никаких батников и консоли: скачал, нажал «Подобрать и включить» — Discord и YouTube работают.

Это не форк: программа сама скачивает свежий релиз zapret с GitHub и работает поверх него, так что все обновления движка ты получаешь в один клик.

## Возможности

- **⚡ Автоподбор** — по очереди проверяет все стратегии и оставляет ту, с которой у тебя лучше всего открываются Discord и YouTube. Лидеров перепроверяет дважды, чтобы случайный сбой сети не сбил выбор.
- **Мастер первого запуска** — «Настроим за пару минут»: подбор, включение и автозапуск за одно нажатие.
- **Живой статус** — плашки Discord и YouTube: зелёная — работает, красная — нет. Подробности по каждому адресу — при наведении.
- **Сторож** — раз в 10 минут тихо проверяет связь и пришлёт уведомление, если провайдер что-то поменял.
- **Диагностика** — найдёт включённый VPN, GoodbyeDPI, старые копии zapret, Adguard, Killer, системный прокси и другое. Что можно — чинит кнопкой.
- **Скопировать отчёт** — вся информация для поддержки в буфер обмена (имя пользователя вырезается). Просто вставь в чат.
- **Запуск вместе с Windows** — ставит службу, обход работает даже без открытого окна.
- **Трей** — вкл/выкл, смена стратегии, проверка связи, очистка кэша Discord.
- **Обновления** — и самой программы, и движка zapret. Настройки и твои списки сохраняются.
- **Подсказки везде** — у каждой настройки кружок «?» с объяснением простыми словами.

## Как пользоваться

1. Скачай [`DreddZapret.exe`](https://github.com/PiloTDredd/DreddZapret/releases/latest/download/DreddZapret.exe) и положи в отдельную папку, например `C:\DreddZapret`.
2. Запусти и разреши права администратора (они нужны драйверу WinDivert).
3. Нажми **«Подобрать и включить»** и подожди 2–4 минуты.

> **Выключи VPN перед автоподбором.** Пока VPN включён, трафик идёт через него, и проверка показывает неверный результат. Программа сама предупредит, если увидит VPN.

Рядом с программой появятся папка `zapret` (движок) и файл настроек `dreddzapret.json`. Программа портативная — ничего не ставит в систему, кроме службы, если ты сам включил автозапуск.

## Частые вопросы

**Антивирус ругается.** zapret использует драйвер WinDivert для работы с сетевыми пакетами — некоторые антивирусы считают это подозрительным. Это ложное срабатывание; подробнее — в [README zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube). Если антивирус удалил `WinDivert64.sys`, программа покажет это в диагностике. Добавь папку программы в исключения.

**Windows пишет «Система Windows защитила ваш компьютер».** Программа не подписана платным сертификатом. Нажми «Подробнее» → «Выполнить в любом случае». Исходники открыты, а exe собирается из них автоматически через GitHub Actions — проверить можно по `SHA256.txt` в релизе.

**Как всё удалить?** «Обслуживание» → «Удалить службы», затем удали папку программы.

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
- [WinDivert](https://reqrypt.org/windivert.html) — перехват пакетов в Windows

## Лицензия

[MIT](LICENSE) © PiloTDredd
