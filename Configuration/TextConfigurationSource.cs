using Microsoft.Extensions.Configuration;

namespace CampusHub.ConfigCenter.Configuration;

public class TextConfigurationSource : IConfigurationSource
{
    public string FilePath { get; set; } = "";

    public IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        var fullPath = Path.IsPathRooted(FilePath)
            ? FilePath
            : Path.Combine(Directory.GetCurrentDirectory(), FilePath);

        return new TextConfigurationProvider(fullPath);
    }
}
