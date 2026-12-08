# Bounded HTTP for tool bootstrap. A single cancellation deadline covers DNS,
# connection, headers and the ENTIRE response body, including slow trickles.
function Invoke-ToolHttp {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][uri]$Uri,
        [string]$Destination = '',
        [hashtable]$Headers = @{},
        [ValidateRange(1,900)][int]$TimeoutSeconds = 30,
        [ValidateRange(1,2147483647)][long]$MaxBytes = 8388608,
        [switch]$Quiet
    )
    if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'Tool bootstrap requires PowerShell 7 or newer' }
    if ($Uri.Scheme -ne 'https' -and !($Uri.Scheme -eq 'http' -and $Uri.IsLoopback)) { throw 'Tool downloads require HTTPS' }
    if (!$Quiet) { Write-Host "Fetching $Name (hard deadline: $TimeoutSeconds seconds)" }
    $handler = [Net.Http.SocketsHttpHandler]::new()
    $handler.ConnectTimeout = [TimeSpan]::FromSeconds([Math]::Min(15,$TimeoutSeconds))
    $handler.MaxAutomaticRedirections = 5
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [Threading.Timeout]::InfiniteTimeSpan
    $deadline = [Threading.CancellationTokenSource]::new($TimeoutSeconds * 1000)
    $request = $null
    $response = $null; $source = $null; $output = $null
    try {
        # GET-only retries before accepting a body. They share the original hard
        # deadline; partial archives are never reopened, overwritten or resumed.
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            if ($request) { $request.Dispose() }
            $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get,$Uri)
            if (!$Headers.ContainsKey('User-Agent')) { $request.Headers.UserAgent.ParseAdd('JellyfinSuite-ToolBootstrap') }
            foreach ($key in $Headers.Keys) { [void]$request.Headers.TryAddWithoutValidation($key,[string]$Headers[$key]) }
            $delay = 200 * [Math]::Pow(2,$attempt - 1) + (Get-Random -Minimum 0 -Maximum 150)
            try { $response = $client.SendAsync($request,[Net.Http.HttpCompletionOption]::ResponseHeadersRead,$deadline.Token).GetAwaiter().GetResult() }
            catch {
                $transient = $false; $failure = $_.Exception
                while ($failure) {
                    if ($failure -is [Net.Http.HttpRequestException] -and [string]$failure.HttpRequestError -in @('NameResolutionError','ConnectionError','ResponseEnded')) { $transient = $true }
                    if ($failure -is [Threading.Tasks.TaskCanceledException] -and !$deadline.IsCancellationRequested) { $transient = $true }
                    $failure = $failure.InnerException
                }
                if (!$transient -or $deadline.IsCancellationRequested -or $attempt -eq 3) { throw }
                if (!$Quiet) { Write-Host "Retrying $Name after a transient connection failure (attempt $($attempt + 1) of 3; same hard deadline)" }
                [void][Threading.Tasks.Task]::Delay([TimeSpan]::FromMilliseconds($delay),$deadline.Token).GetAwaiter().GetResult()
                continue
            }
            if ($response.IsSuccessStatusCode -or [int]$response.StatusCode -notin @(429,502,503,504) -or $attempt -eq 3) { break }
            $retry = $response.Headers.RetryAfter
            if ($retry) {
                $wait = if ($retry.Delta) { $retry.Delta.TotalMilliseconds } elseif ($retry.Date) { ($retry.Date - [DateTimeOffset]::UtcNow).TotalMilliseconds } else { 0 }
                # Do not retry early when the requested delay exceeds our bound.
                if ($wait -gt 30000) { throw "HTTP $([int]$response.StatusCode) fetching $Name" }
                $delay = [Math]::Max($delay,$wait)
            }
            $response.Dispose(); $response = $null
            if (!$Quiet) { Write-Host "Retrying $Name after transient HTTP rejection (attempt $($attempt + 1) of 3; same hard deadline)" }
            [void][Threading.Tasks.Task]::Delay([TimeSpan]::FromMilliseconds($delay),$deadline.Token).GetAwaiter().GetResult()
        }
        if (!$response.IsSuccessStatusCode) { throw "HTTP $([int]$response.StatusCode) fetching $Name" }
        if ($response.Content.Headers.ContentLength -gt $MaxBytes) { throw "Response exceeds size limit for $Name" }
        $source = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
        $output = if ($Destination) { [IO.File]::Open($Destination,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read) } else { [IO.MemoryStream]::new() }
        $buffer = [byte[]]::new(81920); [long]$received = 0
        while (($count = $source.ReadAsync($buffer,0,$buffer.Length,$deadline.Token).GetAwaiter().GetResult()) -gt 0) {
            $received += $count
            if ($received -gt $MaxBytes) { throw "Response exceeds size limit for $Name" }
            [void]$output.WriteAsync($buffer,0,$count,$deadline.Token).GetAwaiter().GetResult()
        }
        if (!$Quiet) { Write-Host "Received $Name ($received bytes)" }
        if (!$Destination) { return [Text.Encoding]::UTF8.GetString($output.ToArray()) }
    } catch {
        if ($deadline.IsCancellationRequested) { throw "Timed out fetching $Name after $TimeoutSeconds seconds; no fallback. Partial downloads are preserved and must not be executed." }
        if ($response -and !$response.IsSuccessStatusCode) { throw "HTTP $([int]$response.StatusCode) fetching $Name; no fallback" }
        if ($_.Exception.Message -like 'Response exceeds size limit*') { throw }
        throw "Failed fetching $Name; no fallback. Partial downloads are preserved and must not be executed."
    } finally {
        if ($output) { $output.Dispose() }; if ($source) { $source.Dispose() }
        if ($response) { $response.Dispose() }; if ($request) { $request.Dispose() }; $deadline.Dispose(); $client.Dispose()
    }
}
