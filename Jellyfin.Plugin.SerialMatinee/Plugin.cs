using System;
using System.Collections.Generic;
using Jellyfin.Plugin.SerialMatinee.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>SerialMatinee: plays a Saturday-matinee program (bumper, coming soon, next serial chapter, pre-roll) before movies.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "SerialMatinee";

    public override Guid Id => Guid.Parse("5e7a1d2c-9b4f-4c3e-8a61-0d2f6b9c7e15");

    public override string Description => "Plays the next chapter of your matinee serials (plus bumper, coming soon and pre-roll) before a feature movie, remembering where it left off.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.config.html"
        };
    }
}
