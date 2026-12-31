using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Papst.EventStore.Exceptions;
using Papst.EventStore.FileSystem.Entities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Papst.EventStore.Documents;

namespace Papst.EventStore.FileSystem;

internal class FileSystemEventStore : IEventStore
{
  internal const string IndexFileName = "_index.json";
  private readonly ILoggerFactory _loggerFactory;
  private readonly ILogger<FileSystemEventStore> _logger;
  private readonly string _path;
  private readonly IEventTypeProvider _eventTypeProvider;

  public FileSystemEventStore(ILogger<FileSystemEventStore> logger, IOptions<FileSystemEventStoreOptions> options, ILoggerFactory loggerFactory, IEventTypeProvider eventTypeProvider)
  {
    _loggerFactory = loggerFactory;
    _logger = logger;
    _path = options.Value.Path;
    _eventTypeProvider = eventTypeProvider;

    Directory.CreateDirectory(_path);
  }

  public async Task<IEventStream> CreateAsync(Guid streamId, string targetTypeName, CancellationToken cancellationToken = default) => await CreateAsync(
      streamId,
      targetTypeName,
      null,
      null,
      null,
      null,
      null,
      cancellationToken).ConfigureAwait(false);

  public async Task<IEventStream> CreateAsync(
    Guid streamId,
    string targetTypeName, 
    string? tenantId,
    string? userId,
    string? username,
    string? comment,
    Dictionary<string, string>? additionalMetaData,
    CancellationToken cancellationToken = default)
  {
    string streamPath = Path.Combine(_path, streamId.ToString());
    if (Directory.Exists(streamPath))
    {
      throw new EventStreamAlreadyExistsException(streamId, "The Event Stream already exists!");
    }
    Logging.CreatingEventStream(_logger, streamId, targetTypeName);

    Directory.CreateDirectory(streamPath);

    FileSystemStreamIndexEntity entity = new(streamId,
      DateTimeOffset.Now,
      0,
      0,
      DateTimeOffset.Now,
      targetTypeName,
      null,
      new EventStreamMetaData()
      {
        TenantId = tenantId,
        UserId = userId,
        UserName = username,
        Comment = comment,
        Additional = additionalMetaData,
      });
    await File.WriteAllTextAsync(Path.Combine(streamPath, IndexFileName), JsonSerializer.Serialize(entity), cancellationToken).ConfigureAwait(false);

    IEventStream stream = new FileSystemEventStream(_loggerFactory.CreateLogger<FileSystemEventStream>(), streamPath, entity, _eventTypeProvider);
    return stream;
  }

  public async Task<IEventStream> GetAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    Logging.GetEventStream(_logger, streamId);
    string streamPath = Path.Combine(_path, streamId.ToString());
    if (!Directory.Exists(streamPath))
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream Directory not found");
    }

    string indexFile = Path.Combine(streamPath, IndexFileName);
    if (!File.Exists(indexFile))
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream Index File not found");
    }

    FileSystemStreamIndexEntity? entity = JsonSerializer.Deserialize<FileSystemStreamIndexEntity>(await File.ReadAllTextAsync(indexFile).ConfigureAwait(false));
    if (entity == null)
    {
      throw new EventStreamNotFoundException(streamId, "Index File not readable");
    }

    return new FileSystemEventStream(_loggerFactory.CreateLogger<FileSystemEventStream>(), streamPath, entity,
      _eventTypeProvider);
  }

  public async Task<ILowLevelEventStream> GetLowLevelAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    Logging.GetEventStream(_logger, streamId);
    string streamPath = Path.Combine(_path, streamId.ToString());
    if (!Directory.Exists(streamPath))
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream Directory not found");
    }

    string indexFile = Path.Combine(streamPath, IndexFileName);
    if (!File.Exists(indexFile))
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream Index File not found");
    }

    FileSystemStreamIndexEntity? entity = JsonSerializer.Deserialize<FileSystemStreamIndexEntity>(await File.ReadAllTextAsync(indexFile).ConfigureAwait(false));
    if (entity == null)
    {
      throw new EventStreamNotFoundException(streamId, "Index File not readable");
    }

    return new FileSystemEventStream(_loggerFactory.CreateLogger<FileSystemEventStream>(), streamPath, entity,
      _eventTypeProvider);
  }

  public Task DeleteAsync(Guid streamId, CancellationToken cancellationToken = default)
  {
    Logging.DeletingEventStream(_logger, streamId);
    string streamPath = Path.Combine(_path, streamId.ToString());
    if (!Directory.Exists(streamPath))
    {
      throw new EventStreamNotFoundException(streamId, "Event Stream Directory not found");
    }

    Directory.Delete(streamPath, recursive: true);

    Logging.DeletedEventStream(_logger, streamId);
    return Task.CompletedTask;
  }

  public async Task<EventStorePage> ReadAsync(EventStoreQuery query, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(query);
    query.Validate();

    return EventStorePage.CreateFromUnordered(await FindEventsAsync(query, cancellationToken).ConfigureAwait(false), query);
  }

  public async Task<long> CountAsync(EventStoreFilter filter, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(filter);

    return (await FindEventsAsync(filter, cancellationToken).ConfigureAwait(false)).Count;
  }

  private async Task<List<EventStreamDocument>> FindEventsAsync(EventStoreFilter filter, CancellationToken cancellationToken)
  {
    List<EventStreamDocument> events = [];
    if (filter.MatchesNothing)
    {
      return events;
    }

    Func<EventStreamMetaData, bool>? streamFilter = filter.StreamFilter?.Compile();
    foreach (string streamPath in Directory.EnumerateDirectories(_path))
    {
      string indexFile = Path.Combine(streamPath, IndexFileName);
      if (!Guid.TryParse(Path.GetFileName(streamPath), out Guid streamId)
        || (filter.StreamIds is not null && !filter.StreamIds.Contains(streamId))
        || !File.Exists(indexFile))
      {
        continue;
      }

      FileSystemStreamIndexEntity? entity = JsonSerializer.Deserialize<FileSystemStreamIndexEntity>(
        await File.ReadAllTextAsync(indexFile, cancellationToken).ConfigureAwait(false));

      // NextVersion 0: the stream has been created, but does not have any document yet
      if (entity is null || entity.NextVersion == 0 || (streamFilter is not null && !streamFilter(entity.MetaData)))
      {
        continue;
      }

      FileSystemEventStream stream = new(
        _loggerFactory.CreateLogger<FileSystemEventStream>(), streamPath, entity, _eventTypeProvider);
      await foreach (EventStreamDocument document in stream.ListAsync(0u, cancellationToken).ConfigureAwait(false))
      {
        if (document.DocumentType == EventStreamDocumentType.Event
          && (filter.EventNames is null || filter.EventNames.Contains(document.Name)))
        {
          events.Add(document);
        }
      }

      cancellationToken.ThrowIfCancellationRequested();
    }

    return events;
  }
}
