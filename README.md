# SEVO Pack

Лаунчер и установщик модов для **Starship EVO 26w47a**. Тянет манифест с GitHub и сам раскладывает
компоненты по папке игры. Обновление мода = `git push`; у всех, у кого запущен лаунчер, появляется
кнопка «Обновить всё».

## Что внутри

| Компонент | Тип | По умолчанию | Что делает |
|---|---|---|---|
| `bepinex` | runtime | да | BepInEx 5.4.23.6, без него плагины не грузятся |
| `starship.inventory-sync-fix` | mod | да | склады/конвейеры: хост не сериализует неизменившиеся склады 10 раз в секунду |
| `starship.multiplayer-fix` | mod | да | инвентарь и сейвы: retry, terminal rejection, сохранение при закрытии/кике |
| `starship.assembler-tooltip` | mod | нет | UX ассемблера; на 26w47a ждёт повторного аудита |

Приватные компоненты (Steam-фикс, appid 480) живут в отдельном закрытом репозитории
[`rimgro/sevo-pack-private`](https://github.com/rimgro/sevo-pack-private). Лаунчер подмешивает их,
только если в него вставлен read-only токен GitHub.

## Скачать

Последняя сборка: [`releases/download/launcher/SevoPack.exe`](https://github.com/rimgro/sevo-pack/releases/download/launcher/SevoPack.exe)

Готовый архив для друга (exe + все публичные моды + оффлайн-манифест, ~39 МБ):
[`releases/download/bundle/SevoPack-friend.zip`](https://github.com/rimgro/sevo-pack/releases/download/bundle/SevoPack-friend.zip)

Один exe, ничего ставить не надо. Windows 10/11 x64. SmartScreen может ругаться на неподписанный
бинарник — «Подробнее → Выполнить в любом случае».

## Как пользоваться

1. Запустить `SevoPack.exe`.
2. Указать папку с `Starship EVO.exe` (кнопка «Выбрать папку»). Автопоиск ищет Steam-библиотеки
   и типовые `Games\Starship EVO*`.
3. Отметить нужные компоненты и нажать **«Обновить всё»**.
4. Запускать игру кнопкой **«Играть»** (или как обычно, через exe — разницы нет).

Лаунчер не держит игру открытой и не подменяет запуск: он только раскладывает файлы.

## Как обновлять моды

Правьте файлы в `pack/components/<id>/`, поднимайте `version` в `pack/components.json` и пушьте в
`main`. GitHub Actions пересоберёт ZIP-ы, пересчитает SHA-256, обновит манифест `pack.json` и
разложит всё по релизу `pack`. Лаунчеры увидят новые версии при следующем запуске.

Лаунчер сравнивает и версию, и SHA-256, поэтому поднимать `version` не обязательно: изменённый
DLL подхватится и так.

Если правите исходники плагинов — они лежат в приватном репозитории `sevo-pack-private`
(рядом с Steam-фиксом). Сборка и раскладка DLL:

```powershell
cd ..\sevo-pack-private
.\tools\build-mods.ps1 -Game "M:\Games\Starship EVO 26w47a"
cd ..\sevo-pack; git add -A; git commit -m "update mods"; git push
```

Скрипт собирает `mods/Starship-*` против ассемблей игры и раскладывает DLL в `pack/components/`.
CI дальше делает всё сам.

Лаунчер обновляет сам себя: его версия лежит в том же манифесте, exe перезаписывается на месте.

### Добавить новый мод

```
pack/components/my-mod/
  BepInEx/plugins/MyMod.dll
  BepInEx/plugins/MyMod/...
```

Затем в `pack/components.json`:

```json
{
  "id": "my.mod",
  "name": "My Mod",
  "description": "Что делает.",
  "kind": "mod",
  "version": "1.0.0",
  "package": "zip",
  "target": ".",
  "default": true,
  "requires": ["bepinex"],
  "dir": "components/my-mod"
}
```

`target` — куда распаковывать содержимое архива относительно папки игры. Для плагинов удобно
держать в архиве полный путь `BepInEx/plugins/...` и ставить `target: "."`.

Для пакетов в формате Uplink (`sevo.mod.json` + `payload/`) поставьте `"package": "sevo"` и
`"target": "BepInEx/plugins/SevoManaged/my.mod"`.

## Приватный пак

Токен: GitHub → Settings → Developer settings → Personal access tokens → **Fine-grained**.
Доступ только к `rimgro/sevo-pack-private`, права **Contents: Read-only**. Токен хранится
локально в `%LOCALAPPDATA%\SevoPack\config.json`, зашифрован DPAPI под текущего пользователя.

Без токена приватные компоненты не показываются и не скачиваются. Токен в exe не вшит.

## Структура

```
launcher/            Avalonia-приложение (net8.0, Windows x64, single-file)
  Services/          поиск игры, манифест, установка, состояние, бэкапы
  ViewModels/        список компонентов и команды
pack/components.json описание компонентов и их файлов
pack/components/     исходники компонентов (то, что попадает в ZIP)
tools/publish_pack.py сборка ZIP + публикация релиза и манифеста
tools/make_bundle.py  self-contained архив для друга (exe + моды + оффлайн-манифест)
tests/TestInstall/   end-to-end тест установки/удаления/отката
```

Исходники плагинов и приватный Steam-фикс — в отдельном закрытом репозитории `sevo-pack-private`.

## Что делает установщик

- Скачивает ZIP, проверяет SHA-256, распаковывает в staging.
- Для `mod`: кладёт payload в игру и удаляет файлы прошлой версии, которых больше нет.
- Для `patch`: перед перезаписью складывает оригиналы в `%LOCALAPPDATA%\SevoPack\backup\<время>\`.
- Для `runtime`: распаковывает BepInEx и принудительно ставит `HideManagerGameObject = true`
  в `[Chainloader]` (требование Keel/совместимых модов).
- Ведёт `state.json`: какие файлы поставлены, чтобы чисто удалять и откатывать.
- Защита от zip-slip и от подмены файлов по хэшу.

## Ограничения

- Сборка игры **26w47a**. Плагины аудируют MVID и IL и на другой сборке отключаются сами — это
  ожидаемо, а не баг лаунчера.
- Лаунчер не трогает сохранения и не запускает игру от имени администратора.
- Steam-фикс не публикуется в этом репозитории и не входит в публичный манифест.

## Лицензия

Код лаунчера — MIT. Плагины — MIT (см. исходники). BepInEx — LGPL-2.1, скачивается с официального
релиза. Starship EVO принадлежит разработчикам игры.
