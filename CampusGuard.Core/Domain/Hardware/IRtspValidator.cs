using System.Threading.Tasks;

namespace CampusGuard.Core.Domain.Hardware;

public record RtspValidationResult(
    bool Success, 
    string Message, 
    int Width = 0, 
    int Height = 0, 
    string Codec = ""
);

public interface IRtspValidator
{
    Task<RtspValidationResult> ValidateStreamAsync(string sourceUrl);
}
