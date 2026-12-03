# Пакет оновлення AHK Manager

У цій папці є інсталятор і manifest для beta.18. Файли потрібно додати як assets до публічного GitHub Release.

## Перше завантаження

1. `manifest.json` уже налаштований для `saganruslan25-create/AHK-Manager`.
2. Створіть публічний Release з тегом `v0.1.0-beta.18`. Не позначайте його як prerelease, щоб посилання `releases/latest/download` вказувало на нього.
3. Додайте до Release обидва файли з цієї папки без перейменування:
   - `AHKManager-Setup.exe`
   - `manifest.json`
4. Після встановлення beta.18 застосунок перевірятиме це джерело автоматично. Якщо потрібно, його можна змінити в налаштуваннях оновлень:
   `https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json`

## Наступні версії

Для кожного нового Release замініть інсталятор і manifest. `version` має бути числовою версією збірки, наприклад `0.1.0.19`; оновіть її також у `AssemblyVersion` і `FileVersion` файлу `AHKManager.csproj`. Для `size` та `sha256` використайте розмір і SHA-256 нового `AHKManager-Setup.exe`. Залишайте імена assets незмінними та публікуйте новий Release як останній звичайний реліз, не prerelease.

Manifest та інсталятор мають завантажуватися з того самого HTTPS-хоста. Посилання GitHub Releases у цьому пакеті відповідають цій вимозі.
