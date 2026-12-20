namespace ZZZManager.Core;

public static class AppPaths
{
    public const string ProjectFileName = "ZZZManager.csproj";

    public static string BaseDirectory => AppContext.BaseDirectory;

    public static string DataDirectory => Path.Combine(BaseDirectory, "Data");

    public static string ModelFile => Path.Combine(BaseDirectory, "Resources", "models", "PP-OCRv5_mobile_rec_infer.onnx");

    public static string CharacterDictFile => Path.Combine(BaseDirectory, "Resources", "models", "characterDict.txt");

    /// <summary>
    /// Resolves a data file from the build output first, then from the source tree when the app
    /// runs straight out of bin/ during development.
    /// </summary>
    public static string DataFile(string filename)
    {
        var outputPath = Path.Combine(DataDirectory, filename);
        if (File.Exists(outputPath))
        {
            return outputPath;
        }

        var sourcePath = Path.Combine(FindProjectDirectory(), "Data", filename);
        if (File.Exists(sourcePath))
        {
            return sourcePath;
        }

        return outputPath;
    }

    /// <summary>
    /// Walks up from the binary directory looking for the repository root (the folder holding
    /// ZZZManager.csproj). Returns the binary directory when no source tree is present.
    /// </summary>
    public static string FindProjectDirectory()
    {
        var current = new DirectoryInfo(BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, ProjectFileName)))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return BaseDirectory;
    }
}
