using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AHKManager;

public sealed class ScriptLibraryService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _libraryPath;
    private readonly string _indexPath;

    public ScriptLibraryService(string libraryPath)
    {
        _libraryPath = Path.GetFullPath(libraryPath);
        _indexPath = Path.Combine(_libraryPath, "library.json");
        Directory.CreateDirectory(_libraryPath);
    }

    public string LibraryPath => _libraryPath;
    public bool RecoveredIncompleteEntries { get; private set; }
    public int InitializedIntegrityMetadataCount { get; private set; }

    public void EnsureWritable()
    {
        var probePath = Path.Combine(_libraryPath, $".write-test-{Guid.NewGuid():N}.tmp");
        using var probe = new FileStream(
            probePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            1,
            FileOptions.DeleteOnClose);
    }

    public List<ScriptEntry> LoadEntries()
    {
        RecoveredIncompleteEntries = false;
        InitializedIntegrityMetadataCount = 0;
        if (!File.Exists(_indexPath))
        {
            return [];
        }

        var json = File.ReadAllText(_indexPath);
        var entries = JsonSerializer.Deserialize<List<ScriptEntry>>(json)
            ?? throw new InvalidDataException("Файл библиотеки пуст или имеет неверный формат.");
        var incompleteEntries = entries.Where(entry => string.IsNullOrWhiteSpace(entry.FileName)).ToList();
        entries.RemoveAll(entry => string.IsNullOrWhiteSpace(entry.FileName));
        RecoveredIncompleteEntries = incompleteEntries.Count > 0;
        if (RecoveredIncompleteEntries)
        {
            SaveIndex(entries);
        }

        var initializedIntegrityMetadata = false;
        var initializedStoreVersionMetadata = false;
        foreach (var entry in entries)
        {
            if (!string.Equals(Path.GetFileName(entry.FileName), entry.FileName, StringComparison.Ordinal)
                || !string.Equals(Path.GetExtension(entry.FileName), ".ahk", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("В библиотеке обнаружено некорректное имя файла скрипта.");
            }

            if (!File.Exists(GetScriptPath(entry)))
            {
                throw new FileNotFoundException($"Не найден файл скрипта «{entry.Name}».", entry.FileName);
            }

            if (entry.IntegrityVersion == 0 && string.IsNullOrWhiteSpace(entry.Sha256))
            {
                entry.Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(GetScriptPath(entry))));
                entry.IntegrityVersion = 1;
                InitializedIntegrityMetadataCount++;
                initializedIntegrityMetadata = true;
            }
            else if (entry.IntegrityVersion != 1 || !IsValidSha256(entry.Sha256))
            {
                throw new InvalidDataException($"Для скрипта «{entry.Name}» обнаружена некорректная контрольная сумма.");
            }

            if (entry.StoreProductId.HasValue && string.IsNullOrWhiteSpace(entry.StoreCodeSha256))
            {
                entry.StoreCodeSha256 = entry.Sha256;
                initializedStoreVersionMetadata = true;
            }
            else if (!string.IsNullOrWhiteSpace(entry.StoreCodeSha256)
                && !IsValidSha256(entry.StoreCodeSha256))
            {
                throw new InvalidDataException($"Для скрипта «{entry.Name}» обнаружена некорректная контрольная сумма версии магазина.");
            }
        }

        if (initializedIntegrityMetadata || initializedStoreVersionMetadata)
        {
            SaveIndex(entries);
        }

        return entries;
    }

    public void CopyLibraryTo(string destinationPath)
    {
        var destination = Path.GetFullPath(destinationPath);
        if (string.Equals(destination, _libraryPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Directory.CreateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new IOException("Выбранная папка не пуста. Выбери пустую папку, чтобы безопасно перенести туда библиотеку.");
        }

        var entries = LoadEntries();
        var copiedFiles = new List<string>();
        try
        {
            foreach (var entry in entries)
            {
                var destinationFile = Path.Combine(destination, entry.FileName);
                File.Copy(GetScriptPath(entry), destinationFile);
                copiedFiles.Add(destinationFile);
            }

            if (File.Exists(_indexPath))
            {
                var destinationIndex = Path.Combine(destination, Path.GetFileName(_indexPath));
                File.Copy(_indexPath, destinationIndex);
                copiedFiles.Add(destinationIndex);
            }
        }
        catch
        {
            foreach (var copiedFile in copiedFiles)
            {
                File.Delete(copiedFile);
            }

            throw;
        }
    }

    public string ReadCode(ScriptEntry entry)
    {
        using var scriptStream = OpenVerifiedScript(entry);
        using var reader = new StreamReader(scriptStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public FileStream OpenVerifiedScript(ScriptEntry entry)
    {
        var scriptPath = GetScriptPath(entry);
        var scriptStream = new FileStream(
            scriptPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        try
        {
            if ((File.GetAttributes(scriptPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"Файл скрипта «{entry.Name}» является ссылкой и не может быть запущен.");
            }

            if (!IsValidSha256(entry.Sha256))
            {
                throw new InvalidDataException($"Для скрипта «{entry.Name}» отсутствует корректная контрольная сумма.");
            }

            var expectedHash = Convert.FromHexString(entry.Sha256);
            var actualHash = SHA256.HashData(scriptStream);
            if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            {
                throw new InvalidDataException(
                    $"Файл скрипта «{entry.Name}» изменился после сохранения. Запуск заблокирован — откройте файл и проверьте его содержимое.");
            }

            scriptStream.Position = 0;
            return scriptStream;
        }
        catch
        {
            scriptStream.Dispose();
            throw;
        }
    }

    public void DeleteEntry(ScriptEntry entry, IEnumerable<ScriptEntry> entries)
    {
        var scriptPath = GetScriptPath(entry);
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException($"Не найден файл скрипта «{entry.Name}».", scriptPath);
        }

        var originalScript = File.ReadAllBytes(scriptPath);
        var originalIndex = File.Exists(_indexPath) ? File.ReadAllBytes(_indexPath) : null;
        try
        {
            File.Delete(scriptPath);
            SaveIndex(entries.Where(savedEntry => savedEntry.Id != entry.Id));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            try
            {
                if (!File.Exists(scriptPath))
                {
                    File.WriteAllBytes(scriptPath, originalScript);
                }

                if (originalIndex is null)
                {
                    if (File.Exists(_indexPath))
                    {
                        File.Delete(_indexPath);
                    }
                }
                else
                {
                    File.WriteAllBytes(_indexPath, originalIndex);
                }
            }
            catch (Exception recoveryException) when (
                recoveryException is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
                throw new IOException(
                    "Не удалось удалить скрипт или восстановить библиотеку после ошибки.",
                    new AggregateException(exception, recoveryException));
            }

            throw;
        }
    }

    public ScriptEntry ImportFile(string sourcePath, ICollection<ScriptEntry> entries)
    {
        if (!string.Equals(Path.GetExtension(sourcePath), ".ahk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Можно импортировать только файлы .ahk.");
        }

        var code = File.ReadAllText(sourcePath);
        var entry = new ScriptEntry
        {
            Name = Path.GetFileNameWithoutExtension(sourcePath),
            Version = DetectVersion(code)
        };

        SaveEntry(entry, code, entries);
        return entry;
    }

    public void SaveEntry(ScriptEntry entry, string code, IEnumerable<ScriptEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(entry.FileName))
        {
            entry.FileName = CreateFileName(entry.Name, entry.Id, entries);
        }

        var scriptPath = GetScriptPath(entry);
        var temporaryPath = scriptPath + ".tmp";
        File.WriteAllText(temporaryPath, code, new UTF8Encoding(false));
        File.Move(temporaryPath, scriptPath, true);
        entry.Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(scriptPath)));
        entry.IntegrityVersion = 1;
        entry.UpdatedAt = DateTime.Now;
        var savedEntries = entries.Contains(entry) ? entries : entries.Append(entry);
        SaveIndex(savedEntries.Where(savedEntry => !string.IsNullOrWhiteSpace(savedEntry.FileName)));
    }

    public static string ComputeCodeSha256(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false).GetBytes(code)));
    }

    private void SaveIndex(IEnumerable<ScriptEntry> entries)
    {
        var temporaryPath = _indexPath + ".tmp";
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
        File.Move(temporaryPath, _indexPath, true);
    }

    private string CreateFileName(string name, Guid id, IEnumerable<ScriptEntry> entries)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeName = new string(name.Trim().Select(character =>
            invalidCharacters.Contains(character) ? '_' : character).ToArray()).Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "Script";
        }

        var fileName = safeName + ".ahk";
        var existingNames = entries.Select(entry => entry.FileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingNames.Contains(fileName) || File.Exists(Path.Combine(_libraryPath, fileName)))
        {
            fileName = $"{safeName}-{id.ToString("N")[..8]}.ahk";
        }

        return fileName;
    }

    private string GetScriptPath(ScriptEntry entry) => Path.Combine(_libraryPath, entry.FileName);

    private static bool IsValidSha256(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        return value.All(Uri.IsHexDigit);
    }

    private static string DetectVersion(string code)
    {
        var requiresMatch = Regex.Match(code, @"(?im)^\s*#Requires\s+AutoHotkey\s+v([12])(?:\.\d+)?\b");
        if (requiresMatch.Success)
        {
            return requiresMatch.Groups[1].Value == "1"
                ? "AutoHotkey v1"
                : "AutoHotkey v2";
        }

        var legacySyntax = Regex.IsMatch(
            code,
            @"(?im)^\s*(?:#IfWin(?:Active|Exist)\b|IfWin(?:Active|Exist)\b|(?:Send|SendInput|SendRaw|SendEvent|MsgBox|SetTimer|WinActivate|WinWait|Run|Click|StringReplace|Gui)\s*,)");
        return legacySyntax ? "AutoHotkey v1" : "AutoHotkey v2";
    }
}
