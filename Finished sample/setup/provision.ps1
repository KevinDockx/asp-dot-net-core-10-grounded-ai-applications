<#
.SYNOPSIS
    Creates the Azure resources for Building Grounded AI Applications with .NET.

.DESCRIPTION
    Uses your Azure CLI sign-in (az login) to create one resource group containing:
      - a Microsoft Foundry resource and project, with a gpt-5-mini chat deployment
        and a text-embedding-3-small embedding deployment
      - an Azure AI Search service on the Basic tier, with the semantic ranker on the free plan
    It then gives your own account the three roles the course needs and prints the
    values to put in the appsettings.json files.

    The Foundry resource and the Search service need names that are unique across Azure,
    so their names, and the resource group's, end with a random six-character suffix. The suffix is stored as a tag on
    the resource group, and running the script again reuses it, so a rerun completes or
    updates the same resources instead of creating a second set.

    See README.md in this folder for what gets created, what it costs, and how to delete it.

.PARAMETER Location
    Azure region for every resource. It must offer gpt-5-mini and text-embedding-3-small
    as GlobalStandard deployments, and Azure AI Search Basic.

.PARAMETER SearchLocation
    Optional region for the Azure AI Search service only. Use it when Location has no
    capacity for new Search services. Defaults to Location.

.PARAMETER SubscriptionId
    Subscription to use. Defaults to the current Azure CLI subscription.

.PARAMETER Suffix
    Six lowercase letters or digits. Overrides the random or reused suffix.

.EXAMPLE
    .\setup\provision.ps1 -Location swedencentral

.EXAMPLE
    .\setup\provision.ps1 -Location swedencentral -SearchLocation westeurope

.PARAMETER ChatCapacity
    gpt-5-mini deployment capacity, in thousands of tokens per minute.

.PARAMETER EmbeddingCapacity
    text-embedding-3-small deployment capacity, in thousands of tokens per minute.

.EXAMPLE
    .\setup\provision.ps1 -Location swedencentral
#>
[CmdletBinding()]
param(
    [string] $Location = 'swedencentral',
    [string] $SearchLocation,
    [string] $SubscriptionId,
    [ValidatePattern('^[a-z0-9]{6}$')]
    [string] $Suffix,
    [ValidateRange(1, 1000)]
    [int] $ChatCapacity = 50,
    [ValidateRange(1, 1000)]
    [int] $EmbeddingCapacity = 50
)

$ErrorActionPreference = 'Stop'

if (-not $SearchLocation) {
    $SearchLocation = $Location
}
$CourseTag = 'grounded-ai-dotnet'
$ProjectName = 'morrowfield-knowledge'
$ChatModel = @{ Name = 'gpt-5-mini'; Version = '2025-08-07' }
$EmbeddingModel = @{ Name = 'text-embedding-3-small'; Version = '1' }
$FoundryApiVersion = '2025-06-01'
$SearchCreateAttempts = 20
$SearchRetryDelaySeconds = 60

# Runs an az command and returns its standard output lines. Throws with az's own error text when it fails.
function Invoke-Az {
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & az @args 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }

    if ($exitCode -ne 0) {
        $message = ($output | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } |
            ForEach-Object { $_.ToString() }) -join [Environment]::NewLine
        throw "az $(($args | Select-Object -First 3) -join ' ') failed:$([Environment]::NewLine)$message"
    }
    return @($output | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } |
        ForEach-Object { "$_" } | Where-Object { $_ -ne '' })
}

function Invoke-AzJson {
    $text = (Invoke-Az @args) -join [Environment]::NewLine
    if (-not $text) { return $null }
    return $text | ConvertFrom-Json
}

# Calls the Azure Resource Manager REST API with a JSON body passed through a file,
# which avoids quoting problems when PowerShell hands JSON to a native command.
function Invoke-ArmRest([string] $Method, [string] $Url, [hashtable] $Body) {
    $bodyFile = [System.IO.Path]::GetTempFileName()
    try {
        $Body | ConvertTo-Json -Depth 10 | Set-Content -Path $bodyFile -Encoding ascii
        Invoke-Az rest --method $Method --url $Url --body "@$bodyFile" --headers 'Content-Type=application/json' | Out-Null
    }
    finally {
        Remove-Item $bodyFile -ErrorAction SilentlyContinue
    }
}

# Waits until an Azure resource finishes its current create or update operation.
function Wait-ProvisioningSucceeded([string] $Url, [string] $Description) {
    while ($true) {
        $state = @(Invoke-Az rest --method get --url $Url --query properties.provisioningState --output tsv)[0]
        if ($state -eq 'Succeeded') {
            return
        }
        if ($state -in 'Failed', 'Canceled') {
            throw "$Description ended in state $state."
        }
        Start-Sleep -Seconds 5
    }
}

function Write-Step([string] $Message) {
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-Done([string] $Message) {
    Write-Host "    $Message" -ForegroundColor Green
}

function New-RandomSuffix {
    $characters = 'abcdefghijklmnopqrstuvwxyz0123456789'
    return -join (1..6 | ForEach-Object { $characters[(Get-Random -Maximum $characters.Length)] })
}

# 1. Check the Azure CLI sign-in and subscription.
Write-Step 'Checking your Azure CLI sign-in'
if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    throw 'The Azure CLI (az) is not installed. Install it from https://aka.ms/installazurecli and run az login.'
}
try {
    Invoke-Az account show --output none | Out-Null
}
catch {
    throw 'You are not signed in to the Azure CLI. Run az login, then run this script again.'
}
if ($SubscriptionId) {
    Invoke-Az account set --subscription $SubscriptionId | Out-Null
}
$account = Invoke-AzJson account show --output json
Write-Done "Subscription: $($account.name) ($($account.id))"

try {
    $userObjectId = @(Invoke-Az ad signed-in-user show --query id --output tsv)[0]
}
catch {
    throw 'Could not read your signed-in user. Sign in with a user account (az login), not a service principal, so the script can assign your roles.'
}
Write-Done "Signed in as: $($account.user.name)"

# 2. Decide the suffix and the names.
Write-Step 'Choosing resource names'
if (-not $Suffix) {
    $existing = @(Invoke-Az group list --tag "course=$CourseTag" --query '[].tags.suffix' --output tsv |
        Where-Object { $_ -match '^[a-z0-9]{6}$' })
    if ($existing.Count -gt 1) {
        throw "Found more than one resource group tagged course=$CourseTag (suffixes: $($existing -join ', ')). Run the script again with -Suffix to pick one."
    }
    if ($existing.Count -eq 1) {
        $Suffix = $existing[0]
        Write-Done "Reusing suffix '$Suffix' from your existing resource group."
    }
    else {
        $Suffix = New-RandomSuffix
        Write-Done "Generated suffix '$Suffix'."
    }
}

$resourceGroup = "rg-morrowfield-$Suffix"
$foundryName = "morrowfield-foundry-$Suffix"
$searchName = "morrowfield-search-$Suffix"
Write-Done "Resource group:   $resourceGroup ($Location)"
Write-Done "Foundry resource: $foundryName, project $ProjectName"
Write-Done "Search service:   $searchName ($SearchLocation)"

# 3. Check that the region offers both models.
Write-Step "Checking that $Location offers both models"
$models = Invoke-AzJson cognitiveservices model list --location $Location `
    --query '[].{name:model.name, version:model.version, skus:model.skus[].name}' --output json
foreach ($model in @($ChatModel, $EmbeddingModel)) {
    $match = $models | Where-Object { $_.name -eq $model.Name -and $_.version -eq $model.Version -and $_.skus -contains 'GlobalStandard' }
    if (-not $match) {
        throw "$($model.Name) version $($model.Version) is not available as a GlobalStandard deployment in $Location. Choose another region with -Location."
    }
}
Write-Done "$($ChatModel.Name) and $($EmbeddingModel.Name) are available."

# 4. Register the resource providers. This does nothing when they're already registered.
Write-Step 'Registering resource providers'
foreach ($provider in 'Microsoft.CognitiveServices', 'Microsoft.Search') {
    Invoke-Az provider register --namespace $provider --wait | Out-Null
    Write-Done $provider
}

# 5. Resource group.
Write-Step "Creating resource group $resourceGroup"
Invoke-Az group create --name $resourceGroup --location $Location --tags "course=$CourseTag" "suffix=$Suffix" --output none | Out-Null
Write-Done 'Done.'

# 6. Foundry resource and project.
Write-Step "Creating Foundry resource $foundryName"
$foundryExists = Invoke-Az cognitiveservices account list --resource-group $resourceGroup --query "[?name=='$foundryName'].name" --output tsv
if (-not $foundryExists) {
    Invoke-Az cognitiveservices account create --name $foundryName --resource-group $resourceGroup --location $Location `
        --kind AIServices --sku S0 --custom-domain $foundryName --assign-identity --yes --output none | Out-Null
}
$foundryId = @(Invoke-Az cognitiveservices account show --name $foundryName --resource-group $resourceGroup --query id --output tsv)[0]
$foundryUrl = "https://management.azure.com$($foundryId)?api-version=$FoundryApiVersion"
Wait-ProvisioningSucceeded -Url $foundryUrl -Description 'Creating the Foundry resource'
$projectsEnabled = @(Invoke-Az rest --method get --url $foundryUrl --query properties.allowProjectManagement --output tsv)[0]
if ($projectsEnabled -ne 'true') {
    Invoke-ArmRest -Method patch -Url $foundryUrl -Body @{ properties = @{ allowProjectManagement = $true } }
    Wait-ProvisioningSucceeded -Url $foundryUrl -Description 'Enabling projects on the Foundry resource'
}
Write-Done 'Done.'

Write-Step "Creating Foundry project $ProjectName"
$projectsUrl = "https://management.azure.com$foundryId/projects?api-version=$FoundryApiVersion"
$projectUrl = "https://management.azure.com$foundryId/projects/$($ProjectName)?api-version=$FoundryApiVersion"
$projectExists = Invoke-Az rest --method get --url $projectsUrl --query "value[?ends_with(name, '/$ProjectName')].name" --output tsv
if ($projectExists) {
    Write-Done 'Already exists.'
}
else {
    Invoke-ArmRest -Method put -Url $projectUrl -Body @{
        location   = $Location
        identity   = @{ type = 'SystemAssigned' }
        properties = @{
            displayName = 'Morrowfield knowledge assistant'
            description = 'Building Grounded AI Applications with .NET'
        }
    }
    Wait-ProvisioningSucceeded -Url $projectUrl -Description 'Creating the Foundry project'
    Wait-ProvisioningSucceeded -Url $foundryUrl -Description 'Updating the Foundry resource'
    Write-Done 'Done.'
}

# 7. Model deployments. The deployment name is what the code passes as the model name.
$deployments = Invoke-Az cognitiveservices account deployment list --name $foundryName --resource-group $resourceGroup --query '[].name' --output tsv
foreach ($deployment in @(
        @{ Model = $ChatModel; Capacity = $ChatCapacity },
        @{ Model = $EmbeddingModel; Capacity = $EmbeddingCapacity })) {
    $deploymentName = $deployment.Model.Name
    Write-Step "Creating deployment $deploymentName ($($deployment.Capacity)K tokens per minute)"
    if ($deployments -contains $deploymentName) {
        Write-Done 'Already exists.'
        continue
    }
    Invoke-Az cognitiveservices account deployment create --name $foundryName --resource-group $resourceGroup `
        --deployment-name $deploymentName --model-format OpenAI --model-name $deployment.Model.Name `
        --model-version $deployment.Model.Version --sku-name GlobalStandard --sku-capacity $deployment.Capacity --output none | Out-Null
    Write-Done 'Done.'
}

# 8. Azure AI Search. Basic capacity is sometimes temporarily unavailable in a region,
#    so the script retries instead of failing on the first attempt.
Write-Step "Creating Azure AI Search service $searchName in $SearchLocation (this usually takes 10 to 20 minutes)"
for ($attempt = 1; ; $attempt++) {
    $searchState = @(Invoke-Az search service list --resource-group $resourceGroup --query "[?name=='$searchName'].provisioningState" --output tsv)[0]
    while ($searchState -eq 'provisioning') {
        Write-Host '    The service is still being created. Waiting...'
        Start-Sleep -Seconds 30
        $searchState = @(Invoke-Az search service list --resource-group $resourceGroup --query "[?name=='$searchName'].provisioningState" --output tsv)[0]
    }
    if ($searchState -eq 'succeeded') {
        break
    }
    if ($searchState) {
        Write-Host "    Found the service in state '$searchState'. Deleting it before trying again."
        Invoke-Az search service delete --name $searchName --resource-group $resourceGroup --yes | Out-Null
    }
    try {
        Invoke-Az search service create --name $searchName --resource-group $resourceGroup --location $SearchLocation `
            --sku basic --partition-count 1 --replica-count 1 --semantic-search free `
            --auth-options aadOrApiKey --aad-auth-failure-mode http401WithBearerChallenge --output none | Out-Null
        break
    }
    catch {
        if ($_.Exception.Message -notmatch 'ResourcesForSkuUnavailable|InsufficientResourcesAvailable' -or $attempt -ge $SearchCreateAttempts) {
            throw
        }
        Write-Host "    Azure AI Search has no capacity for new services in $SearchLocation right now (attempt $attempt of $SearchCreateAttempts). Retrying in $SearchRetryDelaySeconds seconds."
        Start-Sleep -Seconds $SearchRetryDelaySeconds
    }
}
$searchId = @(Invoke-Az search service show --name $searchName --resource-group $resourceGroup --query id --output tsv)[0]
Write-Done 'Done.'

# 9. Roles for your own account. The code signs in as you, so it needs no keys.
$roles = @(
    @{ Role = 'Search Service Contributor'; Scope = $searchId },
    @{ Role = 'Search Index Data Contributor'; Scope = $searchId },
    @{ Role = 'Cognitive Services OpenAI User'; Scope = $foundryId }
)
foreach ($assignment in $roles) {
    Write-Step "Assigning $($assignment.Role) to your account"
    $existingAssignment = Invoke-Az role assignment list --assignee $userObjectId --role $assignment.Role `
        --scope $assignment.Scope --query '[].id' --output tsv
    if ($existingAssignment) {
        Write-Done 'Already assigned.'
        continue
    }
    Invoke-Az role assignment create --assignee-object-id $userObjectId --assignee-principal-type User `
        --role $assignment.Role --scope $assignment.Scope --output none | Out-Null
    Write-Done 'Done.'
}

# 10. The values for the appsettings.json files.
$inferenceEndpoint = "https://$foundryName.openai.azure.com/openai/v1/"
$searchEndpoint = "https://$searchName.search.windows.net"

Write-Host ''
Write-Host 'All resources are ready. Put these values in the appsettings.json files:' -ForegroundColor Green
Write-Host ''
Write-Host "  Foundry:InferenceEndpoint        $inferenceEndpoint"
Write-Host "  Foundry:ChatDeploymentName       $($ChatModel.Name)"
Write-Host "  Foundry:EmbeddingDeploymentName  $($EmbeddingModel.Name)"
Write-Host "  AzureAISearch:Endpoint           $searchEndpoint"
Write-Host ''
Write-Host 'Role assignments can take a few minutes to take effect.'
Write-Host 'Search Basic is billed for as long as it exists. When you have finished the course, delete everything with:'
Write-Host ''
Write-Host "  az group delete --name $resourceGroup --yes"
Write-Host "  az cognitiveservices account purge --name $foundryName --resource-group $resourceGroup --location $Location"
