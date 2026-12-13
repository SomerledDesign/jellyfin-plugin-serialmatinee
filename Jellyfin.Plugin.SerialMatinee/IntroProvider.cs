using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>The single intro provider that returns the whole ordered matinee program.</summary>
public class IntroProvider : IIntroProvider
{
    private readonly MatineeService _matinee;
    private readonly ILogger<IntroProvider> _logger;

    public IntroProvider(MatineeService matinee, ILogger<IntroProvider> logger)
    {
        _matinee = matinee;
        _logger = logger;
    }

    public string Name => "SerialMatinee";

    public Task<IEnumerable<IntroInfo>> GetIntros(BaseItem item, User user)
    {
        try
        {
            return Task.FromResult(_matinee.GetProgram(item, user));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SerialMatinee: error building program");
            return Task.FromResult(Enumerable.Empty<IntroInfo>());
        }
    }
}
