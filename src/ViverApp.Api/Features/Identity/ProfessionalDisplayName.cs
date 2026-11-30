using ViverApp.Api.Infrastructure.Persistence.Generated.Entities;

namespace ViverApp.Api.Features.Identity;

public static class ProfessionalDisplayName
{
    public static string From(ProfessionalProfile profile) => Format(profile.Account.FullName, profile.ProfessionalTitle);

    public static string Format(string name, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return name;

        name = name.Trim();
        title = title.Trim();
        var space = name.IndexOf(' ');
        if (space > 0)
        {
            // Some older profiles already stored an honorific in the name.
            var prefix = name[..space].TrimEnd('.').ToLowerInvariant();
            if (prefix is "dr" or "dra" or "doutor" or "doutora" or "psic" or "psicólogo" or "psicóloga"
                || prefix == title.TrimEnd('.').ToLowerInvariant())
                name = name[(space + 1)..].TrimStart();
        }
        return $"{title} {name}";
    }
}
