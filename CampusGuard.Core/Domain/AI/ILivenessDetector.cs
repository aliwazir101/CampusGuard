using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Domain.AI;

public record LivenessResult(bool IsLive, float LivenessScore);

public interface ILivenessDetector
{
    Task<LivenessResult> VerifyLivenessAsync(byte[] cropBytes, CoreFaceDetection detection);
}
