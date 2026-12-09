namespace Rana.Api.Auth;

/// <summary>
/// 서버 전체에서 동시에 도는 비밀번호 해시(PBKDF2) 수를 제한한다. 로그인마다 해시가 돌고 없는 아이디에도 더미 해시가 돌아,
/// 제한이 없으면 로그인하지 않은 사람이 CPU를 소진시킬 수 있다. 자리가 없으면 기다리고, 기다리는 요청이 한도를 넘으면 null을 돌려준다(429).
/// 로그인 시도를 선점하기 전에 자리를 얻어야 한다. 거꾸로 하면 429가 날 때 시도 횟수만 쓰여 정상 사용자가 잠긴다.
/// IP별 속도 제한은 리버스 프록시 설정(ForwardedHeaders)을 정할 때 함께 둔다.
/// </summary>
public sealed class PasswordHashGate
{
    private readonly SemaphoreSlim _slots;
    private readonly int _queueLimit;
    private int _waiting;

    public PasswordHashGate(IConfiguration configuration)
    {
        var concurrency = Math.Max(1, configuration.GetValue("Rana:Auth:MaxConcurrentHashes", Environment.ProcessorCount));
        _slots = new SemaphoreSlim(concurrency, concurrency);
        _queueLimit = Math.Max(0, configuration.GetValue("Rana:Auth:HashQueueLimit", concurrency * 8));
    }

    /// <summary>자리를 얻으면 반납용 객체를, 기다리는 요청이 이미 한도만큼 있으면 null을 돌려준다.</summary>
    public async Task<IDisposable?> EnterAsync(CancellationToken cancellationToken)
    {
        if (_slots.Wait(0))
        {
            return new Slot(_slots);
        }

        if (Interlocked.Increment(ref _waiting) > _queueLimit)
        {
            Interlocked.Decrement(ref _waiting);
            return null;
        }

        try
        {
            await _slots.WaitAsync(cancellationToken);
            return new Slot(_slots);
        }
        finally
        {
            Interlocked.Decrement(ref _waiting);
        }
    }

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
