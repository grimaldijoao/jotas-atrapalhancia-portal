using Headless.Shared.Abstractions;
using System.Reflection;
using TwitchLib.Api.Helix.Models.ChannelPoints.CreateCustomReward;

namespace Headless.Shared
{
    public class TwitchAtrapalhanciaBuilder : BaseAtrapalhanciaBuilder<Dictionary<string, CreateCustomRewardsRequest>>
    {
        protected override Dictionary<string, CreateCustomRewardsRequest> ParseAtrapalhanciaAssemblies(IEnumerable<MethodInfo> taskMethodInfos)
        {
            var rewards = new Dictionary<string, CreateCustomRewardsRequest>();

            foreach (MethodInfo mi in taskMethodInfos)
            {
                var metadata = mi.CustomAttributes.First(x => x.AttributeType.Name is "Atrapalhancia" or "AtrapalhanciaAttribute");
                rewards.Add(mi.Name.ToLowerInvariant(), new CreateCustomRewardsRequest {
                    Title = metadata.ConstructorArguments[0].Value?.ToString() ?? mi.Name,
                    Cost = Convert.ToInt32(metadata.ConstructorArguments[1].Value),
                    BackgroundColor = "#0AE6BB",
                    IsEnabled = true
                });
            }

            return rewards;
        }
    }
}
