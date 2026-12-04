using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace PhasmoEditor.Core;

public sealed record SaveSnapshot(string Path, byte[] Original, Es3Document Document,
    int Money, int Level, int Prestige);

public sealed class SaveService
{
    private static readonly string[] Fields = ["PlayersMoney", "NewLevel", "Prestige"];
    private const string Password = "t36gref9u84y7f43g";
    private const int MaxFileBytes = Es3Document.MaxTextLength * 4 + 32;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public SaveSnapshot Load(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        var bytes = ReadFile(path);
        var doc = Decode(bytes);
        return new(path, bytes, doc, ReadValue(doc, Fields[0]), ReadValue(doc, Fields[1]), ReadValue(doc, Fields[2]));
    }

    public string Save(SaveSnapshot snapshot, int money, int level, int prestige)
    {
        if (money < 0 || level < 0 || prestige < 0)
            throw SaveErrors.Tag(new ArgumentException("Values cannot be negative."), "NegativeValues");
        var editor = new Es3TextEditor(snapshot.Document);
        var values = new[] { money, level, prestige };
        for (int i = 0; i < Fields.Length; i++) editor.SetInteger(values[i], Fields[i], "value");
        string text = editor.Apply();
        if (text == snapshot.Document.OriginalText) return string.Empty;
        var updated = ParseDocument(text);
        var encrypted = Encode(updated);
        if (!string.Equals(text, Decode(encrypted).OriginalText, StringComparison.Ordinal))
            throw SaveErrors.Tag(new InvalidDataException("Verification failed."), "VerificationFailed");
        return Replace(snapshot, encrypted);
    }

    public string Restore(SaveSnapshot current, string backupPath)
    {
        var backup = Load(backupPath);
        return Replace(current, backup.Original);
    }

    public string Restore(string currentPath, string backupPath)
    {
        var backup = Load(backupPath);
        var path = System.IO.Path.GetFullPath(currentPath);
        var current = new SaveSnapshot(path, ReadFile(path), backup.Document,
            backup.Money, backup.Level, backup.Prestige);
        return Replace(current, backup.Original);
    }

    public static string BackupDirectory(string path) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "PhasmoEditorBackups");

    public static string[] Backups(string path)
    {
        var directory = BackupDirectory(path);
        var prefix = System.IO.Path.GetFileName(path) + ".";
        var backups = Directory.Exists(directory)
            ? Directory.GetFiles(directory).Where(p => System.IO.Path.GetFileName(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && p.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)).OrderDescending().ToArray()
            : [];
        var legacy = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!,
            System.IO.Path.GetFileNameWithoutExtension(path) + "Backup" + System.IO.Path.GetExtension(path));
        return File.Exists(legacy) ? [.. backups, legacy] : backups;
    }

    public static string[] Discover(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(directory, "SaveFile.txt", options)
            .Where(p => !p.Split(System.IO.Path.DirectorySeparatorChar).Contains("PhasmoEditorBackups", StringComparer.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static int ReadValue(Es3Document document, string field)
    {
        Es3Node value;
        try { value = document.Root.RequiredProperty(field).RequiredProperty("value"); }
        catch (FormatException ex)
        {
            throw SaveErrors.Tag(new InvalidDataException("Missing or ambiguous field: " + field, ex), "MissingOrDuplicateField", field);
        }
        if (value.Kind != Es3NodeKind.Number || !int.TryParse(value.RawText, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out int number))
            throw SaveErrors.Tag(new InvalidDataException($"Unsupported field: {field}."), "InvalidField", field);
        return number;
    }

    private static byte[] ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes)
                throw SaveErrors.Tag(new InvalidDataException("Save exceeds size limit."), "SaveTooLarge");
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw SaveErrors.Tag(ex, "ReadFailed"); }
    }

    public static Es3Document Decode(byte[] bytes)
    {
        if (bytes.Length < 32 || bytes.Length > MaxFileBytes || (bytes.Length - 16) % 16 != 0)
            throw SaveErrors.Tag(new InvalidDataException("Unsupported encrypted save length."), "InvalidFormat");
        byte[] plain;
        try
        {
            using var aes = Aes.Create();
            aes.IV = bytes[..16];
            aes.Key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Password), aes.IV, 100, HashAlgorithmName.SHA1, 16);
            plain = aes.DecryptCbc(bytes[16..], aes.IV, PaddingMode.PKCS7);
        }
        catch (CryptographicException ex)
        { throw SaveErrors.Tag(new InvalidDataException("Could not decrypt the save.", ex), "DecryptFailed"); }
        string text;
        try { text = Utf8.GetString(plain); }
        catch (DecoderFallbackException ex)
        { throw SaveErrors.Tag(new InvalidDataException("Invalid UTF-8 save text.", ex), "TextDecodeFailed"); }
        return ParseDocument(text);
    }

    private static Es3Document ParseDocument(string text)
    {
        Es3Document document;
        try { document = Es3Document.Parse(text); }
        catch (Es3ParseException ex)
        { throw SaveErrors.Tag(new InvalidDataException("ES3 syntax error.", ex), "Es3SyntaxFailed", ex.Offset); }
        if (document.Root.Kind != Es3NodeKind.Object)
            throw SaveErrors.Tag(new InvalidDataException("Expected an ES3 object."), "ExpectedObject");
        foreach (var field in Fields) ReadValue(document, field);
        return document;
    }

    public static byte[] Encode(Es3Document document)
    {
        // Validate the immutable source document before encryption; never serialize it as JSON.
        ParseDocument(document.OriginalText);
        try
        {
            using var aes = Aes.Create();
            aes.GenerateIV();
            aes.Key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Password), aes.IV, 100, HashAlgorithmName.SHA1, 16);
            var encrypted = aes.EncryptCbc(Utf8.GetBytes(document.OriginalText), aes.IV, PaddingMode.PKCS7);
            return [.. aes.IV, .. encrypted];
        }
        catch (Exception ex) when (ex is CryptographicException or EncoderFallbackException)
        { throw SaveErrors.Tag(new InvalidDataException("Could not encrypt the save.", ex), "EncryptFailed"); }
    }

    private static string Replace(SaveSnapshot snapshot, byte[] replacement)
    {
        var directory = System.IO.Path.GetDirectoryName(snapshot.Path)!;
        var temporary = System.IO.Path.Combine(directory, ".phasmoeditor-" + Guid.NewGuid().ToString("N") + ".tmp");
        var backupDir = BackupDirectory(snapshot.Path);
        var backup = System.IO.Path.Combine(backupDir, System.IO.Path.GetFileName(snapshot.Path) + "."
            + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") + "." + Guid.NewGuid().ToString("N") + ".bak");
        try
        {
            Directory.CreateDirectory(backupDir);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(replacement);
                stream.Flush(true);
            }
            if (!ReadFile(temporary).AsSpan().SequenceEqual(replacement))
                throw SaveErrors.Tag(new InvalidDataException("Temporary file verification failed."), "VerificationFailed");
            if (!ReadFile(snapshot.Path).AsSpan().SequenceEqual(snapshot.Original))
                throw SaveErrors.Tag(new IOException("The save changed after loading."), "FileChanged");
            // Atomic replacement preserves the previous destination in the existing backup archive.
            File.Replace(temporary, snapshot.Path, backup);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ex.Data["MessageKey"] is null) SaveErrors.Tag(ex, "WriteFailed");
            throw;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

internal static class SaveErrors
{
    public static T Tag<T>(T exception, string key, params object[] arguments) where T : Exception
    {
        exception.Data["MessageKey"] = key;
        exception.Data["MessageArguments"] = arguments;
        return exception;
    }
}
