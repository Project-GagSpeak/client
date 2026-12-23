using GagSpeak.Gui.Components;
using GagSpeak.Gui.MainWindow;
using GagSpeak.Gui.Profile;
using GagSpeak.Kinksters;
using GagSpeak.PlayerClient;
using GagSpeak.Services.Mediator;
using GagSpeak.Services.Textures;
using GagSpeak.Services.Tutorial;
using GagSpeak.WebAPI;
using GagspeakAPI.User;

namespace GagSpeak.Services;

public class UiFactory
{
    // Generic Classes
    private readonly ILoggerFactory _loggerFactory;
    private readonly GagspeakMediator _mediator;
    private readonly MainHub _hub;
    private readonly KinksterManager _kinksters;
    private readonly SidePanelPair _sidePanelPair;
    private readonly CosmeticService _cosmetics;
    private readonly KinkPlateLight _kinkPlateLight;
    private readonly KinkPlateService _kinkPlates;
    private readonly TextureService _textures;
    private readonly HypnoEffectManager _hypnoManager;
    private readonly TutorialService _guides;

    public UiFactory(ILoggerFactory loggerFactory, GagspeakMediator mediator,
        MainConfig config, ImageImportTool imageImport, MainHub hub, KinksterManager kinksters,
        SidePanelPair sidePanelPair, CosmeticService cosmetics, KinkPlateLight lightPlate,
        KinkPlateService kinkPlates, TextureService textures, HypnoEffectManager hypnoManager,
        TutorialService guides)
    {
        _loggerFactory = loggerFactory;
        _mediator = mediator;
        _hub = hub;
        _kinksters = kinksters;
        _sidePanelPair = sidePanelPair;
        _cosmetics = cosmetics;
        _kinkPlateLight = lightPlate;
        _kinkPlates = kinkPlates;
        _textures = textures;
        _hypnoManager = hypnoManager;
        _guides = guides;
    }

    public KinkPlateUI CreateStandaloneKinkPlateUi(Kinkster pair)
    {
        return new KinkPlateUI(_loggerFactory.CreateLogger<KinkPlateUI>(), _mediator,
            _kinksters, _kinkPlates, _cosmetics, _textures, pair);
    }

    public KinkPlateLightUI CreateStandaloneKinkPlateLightUi(UserData pairUserData)
    {
        return new KinkPlateLightUI(_loggerFactory.CreateLogger<KinkPlateLightUI>(), _mediator,
            _kinkPlateLight, _kinkPlates, _kinksters, pairUserData);
    }

    public KinksterInteractionsUI CreateStandaloneKinksterInteractionsUi(Kinkster pair)
    {
        return new KinksterInteractionsUI(_loggerFactory.CreateLogger<KinksterInteractionsUI>(), _mediator,
            _hub, _sidePanelPair, _textures, _hypnoManager, _guides, pair);
    }
}
