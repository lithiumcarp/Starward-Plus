namespace Starward.Core.GameRecord.Planet;

public interface IGameRecordPlanetClient : IGameRecordClient
{
    Task<PlanetBasicInfo> GetBasicInfoAsync(GameRecordRole role, CancellationToken cancellationToken = default);

}
