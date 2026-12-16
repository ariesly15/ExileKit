using ExileKit.Core;
using Xunit;

namespace ExileKit.Tests
{
    /// <summary>五军保护：军团资源按封顶档位处理，非军团资源不受影响。</summary>
    public class LegionProtectTests
    {
        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 2)]   // 「全部去除」对军团降级为「大量去除」
        public void 粒子_保护时最多到大量去除(int level, int expected)
            => Assert.Equal(expected, PerformancePatches.EffectiveParticleLevel(level, true));

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 1)]
        [InlineData(2, 2)]
        [InlineData(3, 3)]
        public void 粒子_未保护时档位原样(int level, int expected)
            => Assert.Equal(expected, PerformancePatches.EffectiveParticleLevel(level, false));

        [Fact]
        public void 粒子_保护时封顶值为大量去除的5()
        {
            Assert.Equal(PerformancePatches.ParticleCapHeavy, PerformancePatches.EffectiveParticleCap(3, true));
            Assert.Equal(PerformancePatches.ParticleCapAll, PerformancePatches.EffectiveParticleCap(3, false));
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(2, 1)]   // 泥人在军团里只保留低级
        [InlineData(3, 1)]
        public void 泥人_保护时最多到低级(int level, int expected)
            => Assert.Equal(expected, PerformancePatches.EffectiveMudLevel(level, true));

        [Theory]
        [InlineData("metadata/particles/monster_effects/league_legion/monster/a.pet", true)]
        [InlineData("metadata/effects/spells/monsters_effects/league_legion/epk/b.ao", true)]
        [InlineData("metadata/monsters/legionleague/templar/x.ot", true)]
        [InlineData("art/textures/monsters/legionleaguetemplars/y_colour.dds", true)]
        [InlineData("art/textures/monsters/legionmaraketh/body_normal_dxt5.dds", true)]
        [InlineData("metadata/particles/monster_effects/league_heist/c.pet", false)]
        [InlineData("art/textures/monsters/demonlion_colour.dds", false)]
        [InlineData("metadata/effects/spells/fireball/d.ao", false)]
        public void 军团路径识别(string path, bool expected)
            => Assert.Equal(expected, PerformancePatches.IsLegionPath(path));
    }
}
