using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using TicketBooking.Messaging.Options;

namespace TicketBooking.Messaging.RabbitMq;

/// <summary>
/// Quản lý kết nối IConnection dùng lâu dài với cơ chế tự động khôi phục và đồng bộ luồng an toàn.
/// </summary>
public sealed class RabbitMqConnectionProvider : IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqConnectionProvider> _logger;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;
    private volatile bool _subscriberConnected;

    public RabbitMqConnectionProvider(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqConnectionProvider> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public RabbitMqOptions Options => _options;
    public bool IsConnected => _connection is { IsOpen: true } || _subscriberConnected;

    public void ReportSubscriberConnection(bool isConnected)
    {
        _subscriberConnected = isConnected;
    }

    public async Task<IConnection> GetOrCreateConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(Math.Max(1, _options.NetworkRecoveryIntervalSeconds))
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _logger.LogInformation(
                "[RabbitMQ] Đã kết nối tới {Host}:{Port} (AutomaticRecovery=true).",
                _options.HostName, _options.Port);

            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
        _connectionLock.Dispose();
    }
}
