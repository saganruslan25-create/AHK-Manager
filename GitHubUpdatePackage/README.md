# Пакет оновлення AHK Manager

У цій папці розміщуються інсталятор і manifest поточного релізу. Додайте їх як assets до публічного GitHub Release.

## Реліз 0.9 Preview.2

1. Створіть публічний Release з тегом `v0.9.0-preview.2`. Не позначайте його як prerelease, щоб `releases/latest/download` вказувало на нього.
2. Значення `version` у manifest має бути числовим (`0.9.0.2`), оскільки updater порівнює числові версії збірки.
3. Додайте до Release обидва файли з цієї папки без перейменування:
   - `AHKManager-Setup.exe`
   - `manifest.json`
4. Після встановлення застосунок перевірятиме це джерело автоматично. Якщо потрібно, його можна змінити в налаштуваннях оновлень:
   `https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json`

## Наступні версії

Для кожного нового Release замініть інсталятор і manifest. Збільшуйте числові `AssemblyVersion`, `FileVersion` і `version` manifest узгоджено. Для `size` та `sha256` використайте розмір і SHA-256 нового `AHKManager-Setup.exe`. Залишайте імена assets незмінними та публікуйте новий Release як останній звичайний реліз, не prerelease.

Manifest та інсталятор мають завантажуватися з того самого HTTPS-хоста. Посилання GitHub Releases у цьому пакеті відповідають цій вимозі.
