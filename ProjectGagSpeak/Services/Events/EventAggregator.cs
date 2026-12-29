using Dalamud.Interface.ImGuiNotification;
using GagSpeak.Kinksters;
using GagSpeak.PlayerClient;
using GagSpeak.Services.Mediator;
using Microsoft.Extensions.Hosting;
using GagSpeak.Utils;
using GagSpeak.WebAPI;
using GagSpeak.Services.Configs;

namespace GagSpeak.Services.Events;

/// <summary>
///   Handles the management of logging, storing, and saving collected Events through the plugins lifespan.
/// </summary>
public class EventAggregator : MediatorSubscriberBase, IHostedService
{
    private readonly ILogger<EventAggregator> _logger;
    private readonly MainConfig _config;
    private readonly KinksterManager _pairs;

    private readonly RollingList<InteractionEvent> _events = new(500);
    private readonly SemaphoreSlim _lock = new(1);
    private string CurrentLogName => $"{DateTime.Now:yyyy-MM-dd}-events.log";
    private DateTime _currentTime;

    public EventAggregator(ILogger<EventAggregator> logger, GagspeakMediator mediator, MainConfig config, KinksterManager pairs) 
        : base(logger, mediator)
    {
        _logger = logger;
        _config = config;
        _pairs = pairs;
        // Collect any events sent out.
        Mediator.Subscribe<EventMessage>(this, (msg) =>
        {
            _lock.Wait();
            try
            {
                // see if the interaction events nick is string.Empty; if so, attempt to fetch it from the pairs.
                if (string.IsNullOrEmpty(msg.Event.ApplierNickAliasOrUID))
                {
                    if(msg.Event.ApplierUID == MainHub.UID)
                        msg.Event.ApplierNickAliasOrUID = "Client";
                    else if(_pairs.TryGetNickAliasOrUid(msg.Event.ApplierUID, out var nick))
                        msg.Event.ApplierNickAliasOrUID = nick;
                    else
                        msg.Event.ApplierNickAliasOrUID = "UNK PAIR";
                }

                Logger.LogTrace("Received Event: "+msg.Event.ToString(), LogFilter.EventNotifier);
                _events.Add(msg.Event);
                WriteToFile(msg.Event);
                NotifyAction(msg.Event);
                UnreadInteractionsCount++;
            }
            finally
            {
                _lock.Release();
            }

            RecreateLazy();
            Mediator.Publish(new DTRRefreshMessage());
        });

        // Create a new event list
        EventList = CreateEventLazy();
        // Get the current time on the current day.
        _currentTime = DateTime.Now - TimeSpan.FromDays(1);
    }

    /// <summary>
    /// Public list of events that have been collected and stored in the EventAggregators rolling list.
    /// </summary>
    public Lazy<List<InteractionEvent>> EventList { get; private set; }
    public bool NewEventsAvailable => !EventList.IsValueCreated;
    public static int UnreadInteractionsCount = 0;

    /// <summary>
    /// Recreate the publically accessible list of events.
    /// </summary>
    private void RecreateLazy()
    {
        if (!EventList.IsValueCreated) 
            return;

        EventList = CreateEventLazy();
    }

    /// <summary>
    /// Create a new lazy event list with all the private event data inside.
    /// </summary>
    /// <returns></returns>
    private Lazy<List<InteractionEvent>> CreateEventLazy()
    {
        return new Lazy<List<InteractionEvent>>(() =>
        {
            _lock.Wait();
            try
            {
                return [.. _events];
            }
            finally
            {
                _lock.Release();
            }
        });
    }

    /// <summary>
    /// Write the event data into the event log file.
    /// </summary>
    private void WriteToFile(InteractionEvent receivedEvent)
    {
        if (DateTime.Now.Day != _currentTime.Day)
        {
            try
            {
                _currentTime = DateTime.Now;
                var filesInDirectory = Directory.EnumerateFiles(GsFiles.EventDirectory, "*.log");
                if (filesInDirectory.Skip(10).Any())
                {
                    File.Delete(filesInDirectory.OrderBy(f => new FileInfo(f).LastWriteTimeUtc).First());
                }
            }
            catch (Bagagwa ex)
            {
                _logger.LogWarning(ex, "Could not delete last events");
            }
        }

        var eventLogFile = Path.Combine(GsFiles.EventDirectory, CurrentLogName);
        try
        {
            File.AppendAllLines(eventLogFile, [receivedEvent.ToString()]);
        }
        catch (Bagagwa ex)
        {
            _logger.LogWarning(ex, $"Could not write to event file {eventLogFile}");
        }
    }

    private void NotifyAction(InteractionEvent receivedEvent)
    {
        var location = _config.Data.ActionNotifierLocation;
        if (location is AlertLocation.Nowhere)
            return;

        var title = receivedEvent.InteractionType.ToName();
        var message = $"{receivedEvent.ApplierNickAliasOrUID} ({title}): {receivedEvent.InteractionContent}";
        var notif = new NotificationMessage(title, message, NotificationType.Info);
        Svc.Framework.RunOnFrameworkThread(() => AlertService.ShowNotificationLocationBased(notif, location));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Logger.LogInformation("Started Interaction EventAggregator");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}

