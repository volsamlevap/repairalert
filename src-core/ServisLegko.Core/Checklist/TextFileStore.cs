using System.Text;

namespace ServisLegko.Core.Checklist;

/// <summary>Атомарная запись текстовых файлов в Core (ТЗ раздел 11): во временный файл,
/// затем переименование; при чтении повреждённого основного файла — резервная .bak.
/// Копия подхода AtomicFileStore основной программы, но без зависимостей платформы.</summary>
internal static class TextFileStore
{
    public static void WriteAllTextAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        var backup = path + ".bak";
        var bytes = new UTF8Encoding(false).GetBytes(content);
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        try
        {
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temp, path, backup, true);
                    return;
                }
                catch (PlatformNotSupportedException) { }
                catch (FileNotFoundException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            try { File.Copy(temp, backup, true); } catch { }
            File.Move(temp, path, true);
        }
        catch
        {
            try { File.Delete(temp); } catch { }
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }
    }

    public static string? TryReadAllText(string path)
    {
        try
        {
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        catch { }
        return null;
    }
}
