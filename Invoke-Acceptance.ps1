$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$site = 'Lab4SubscriptionAcceptance'
$base = 'http://127.0.0.1:5185'
$publish = Join-Path $root 'publish/IIS'
$evidence = Join-Path $root 'Результаты/Acceptance'
$dbDir = Join-Path $publish 'App_Data'
$records = [Collections.Generic.List[object]]::new()

function Send-Check($method, $path, $expected, $body = $null, $token = '') {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method), $base + $path)
    $request.Headers.Host = 'localhost:5185'
    if ($token) { $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token) }
    if ($null -ne $body) {
        $json = ConvertTo-Json -InputObject $body -Compress
        $request.Content = [Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json')
    }
    try {
        $response = $http.SendAsync($request).GetAwaiter().GetResult()
        try {
            $status = [int]$response.StatusCode
            $content = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
    $data = $null
    if ($content) {
        try { $data = (ConvertFrom-Json ('{"data":' + $content + '}')).data }
        catch {
            if ($status -eq $expected) { throw }
            $data = @{ bodyExcerpt = $content.Substring(0, [Math]::Min(500, $content.Length)) }
        }
    }
    $safe = if ($path -eq '/api/auth/login') { @{ receivedToken = [bool]$data.token } } else { $data }
    $records.Add([ordered]@{
        method = $method; path = $path; expected = $expected
        actual = $status; response = $safe
    })
    if ($status -ne $expected) {
        throw "$method $path expected $expected, got $status"
    }
    return ,$data
}

function Register-Login($label) {
    $credentials = @{ email = "$label-$([guid]::NewGuid().ToString('N'))@example.com"; password = 'Lab4-Acceptance-Password' }
    $null = Send-Check POST /api/auth/register 201 $credentials
    (Send-Check POST /api/auth/login 200 $credentials).token
}

Add-Type -AssemblyName System.Net.Http
$http = [Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromSeconds(30)
Import-Module WebAdministration -ErrorAction Stop
New-Item -ItemType Directory -Force -Path $evidence, $dbDir | Out-Null
Start-Transcript -Path (Join-Path $evidence 'iis-acceptance.log')
$webPath = Join-Path $publish 'web.config'
$originalWeb = Get-Content -Raw -LiteralPath $webPath
try {
    if (!(Test-Path "IIS:\AppPools\$site")) {
        New-WebAppPool -Name $site | Out-Null
    }
    Set-ItemProperty "IIS:\AppPools\$site" -Name managedRuntimeVersion -Value ''
    if (!(Test-Path "IIS:\Sites\$site")) {
        New-Website -Name $site -ApplicationPool $site -PhysicalPath $publish -Port 5185 -IPAddress '127.0.0.1' -HostHeader 'localhost' | Out-Null
    }
    $identity = 'IIS AppPool\' + $site
    & icacls.exe $publish /grant "${identity}:(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE) { throw 'Unable to allow the lab app pool to read the publication' }
    & icacls.exe $dbDir /grant "${identity}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE) { throw 'Unable to allow the lab app pool to write SQLite data' }

    [xml]$web = $originalWeb
    $app = $web.SelectSingleNode('//aspNetCore')
    $variables = $app.AppendChild($web.CreateElement('environmentVariables'))
        $bytes = [byte[]]::new(48)
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $random.GetBytes($bytes) } finally { $random.Dispose() }
    $key = [Convert]::ToBase64String($bytes)
    $database = 'Data Source=' + (Join-Path $dbDir ('acceptance-' + [guid]::NewGuid().ToString('N') + '.db'))
    foreach ($pair in @{Jwt__Key = $key; ConnectionStrings__DefaultConnection = $database}.GetEnumerator()) {
        $node = $variables.AppendChild($web.CreateElement('environmentVariable'))
        $node.SetAttribute('name', $pair.Key)
        $node.SetAttribute('value', $pair.Value)
    }
    $web.Save($webPath)
    if ((Get-WebAppPoolState -Name $site).Value -ne 'Started') { Start-WebAppPool -Name $site }
    if ((Get-Website -Name $site).State -ne 'Started') { Start-Website -Name $site }

    $ownerToken = Register-Login owner
    $otherToken = Register-Login other
    $today = [datetime]::UtcNow.ToString('yyyy-MM-dd')
    $monthly = Send-Check POST /api/subscriptions 201 @{serviceName='Music';price=300;billingPeriod='monthly';nextPaymentDate=$today} $ownerToken
    $null = Send-Check POST /api/subscriptions 201 @{serviceName='Video';price=1200;billingPeriod='yearly';nextPaymentDate=$today} $ownerToken
    $totals = Send-Check GET /api/analytics/expenses 200 $null $ownerToken
    if ($totals.monthlyExpenses -ne 400 -or $totals.yearlyExpenses -ne 4800) { throw 'Unexpected expense totals' }
    $upcoming = Send-Check GET '/api/payments/upcoming?days=0' 200 $null $ownerToken
    if ($upcoming.Count -ne 2) { throw 'Unexpected payment schedule' }
    $null = Send-Check GET /api/subscriptions 401
    $otherSubs = Send-Check GET /api/subscriptions 200 $null $otherToken
    if ($otherSubs.Count) { throw 'Other account can see subscriptions' }
    $null = Send-Check GET "/api/subscriptions/$($monthly.id)" 404 $null $otherToken
    $null = Send-Check POST /api/payments 404 @{subscriptionId=$monthly.id;amount=300} $otherToken
    $paid = Send-Check POST /api/payments 201 @{subscriptionId=$monthly.id;amount=300} $ownerToken
    Restart-WebAppPool -Name $site
    $history = Send-Check GET /api/payments/history 200 $null $ownerToken
    if ($history.Count -ne 1 -or $history[0].id -ne $paid.id) { throw 'Payment absent after recycling the pool' }
    $null = Send-Check DELETE "/api/subscriptions/$($monthly.id)" 409 $null $ownerToken
    Get-Website -Name $site | Select-Object Name, State, Bindings
    'Acceptance passed'
}
finally {
    ConvertTo-Json -InputObject $records.ToArray() -Depth 10 | Set-Content -LiteralPath (Join-Path $evidence 'acceptance.json') -Encoding utf8
    if ((Get-Website -Name $site -ErrorAction SilentlyContinue).State -eq 'Started') { Stop-Website -Name $site }
    Set-Content -LiteralPath $webPath -Value $originalWeb -Encoding utf8 -NoNewline
    Stop-Transcript
}



