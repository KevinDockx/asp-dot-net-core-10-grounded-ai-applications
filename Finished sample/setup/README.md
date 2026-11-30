# Setting up your Azure environment

The demos in this course use two Azure services: Microsoft Foundry, which hosts the chat and embedding models, and Azure AI Search, which stores and searches the knowledge records. `provision.ps1` creates both for you, gives your own account access to them, and prints the values the `appsettings.json` files need.

## Before you start

- Install the [Azure CLI](https://aka.ms/installazurecli) and sign in with `az login`. The script uses that sign-in for everything it does.
- Make sure the account you signed in with can create resources and assign roles in the subscription, for example as **Owner**, or as **Contributor** plus **User Access Administrator**. The script gives your own account three roles, and **Contributor** alone isn't allowed to do that.
- Sign in as a user, not a service principal. The roles are assigned to the signed-in user.
- Run the script from PowerShell 7 or Windows PowerShell 5.1. If PowerShell refuses to run it because it isn't digitally signed, which can happen with files extracted from a download, unblock it first with `Unblock-File .\setup\provision.ps1`. If script execution is disabled altogether, allow it for the current session only with `Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass`.

## Running the script

From the solution root:

```powershell
.\setup\provision.ps1 -Location swedencentral
```

| Parameter | Default | Purpose |
| --- | --- | --- |
| `-Location` | `swedencentral` | Region for every resource. It must offer `gpt-5-mini` and `text-embedding-3-small` as GlobalStandard deployments, and Azure AI Search Basic. The script checks the models before it creates anything. |
| `-SearchLocation` | Same as `-Location` | Region for the Search service only. Use it when `-Location` has no capacity for new Search services. |
| `-SubscriptionId` | Your current Azure CLI subscription | Subscription to create the resources in. |
| `-Suffix` | Random, or reused | Six lowercase letters or digits added to the resource group, Foundry resource, and Search service names. See [Resource names](#resource-names). |
| `-ChatCapacity` | `50` | `gpt-5-mini` capacity in thousands of tokens per minute. Lower it if your quota is smaller. |
| `-EmbeddingCapacity` | `50` | `text-embedding-3-small` capacity in thousands of tokens per minute. |

Creating the Search service takes most of the time, usually 10 to 20 minutes. When the script finishes, it prints the values for the `Foundry` and `AzureAISearch` sections of the `appsettings.json` files:

```text
  Foundry:InferenceEndpoint        https://morrowfield-foundry-<suffix>.openai.azure.com/openai/v1/
  Foundry:ChatDeploymentName       gpt-5-mini
  Foundry:EmbeddingDeploymentName  text-embedding-3-small
  AzureAISearch:Endpoint           https://morrowfield-search-<suffix>.search.windows.net
```

The script is safe to run again. It skips anything that already exists, so a rerun finishes an interrupted setup instead of starting over.

## What gets created

Everything goes into one resource group, so you can delete it all in one go when you're done.

| Resource | Name | Why the course needs it |
| --- | --- | --- |
| Resource group | `rg-morrowfield-<suffix>` | Keeps every course resource together. It's tagged with `course=grounded-ai-dotnet` and the suffix. |
| Microsoft Foundry resource | `morrowfield-foundry-<suffix>` | Hosts the two model deployments. Its name becomes the inference endpoint, `https://morrowfield-foundry-<suffix>.openai.azure.com/openai/v1/`. |
| Microsoft Foundry project | `morrowfield-knowledge` | The project inside the Foundry resource, where you can find the deployments in the Foundry portal. The code talks to the resource's endpoint, not to the project. |
| Chat deployment | `gpt-5-mini` | Model `gpt-5-mini`, version `2025-08-07`, GlobalStandard. Generates the grounded answers. |
| Embedding deployment | `text-embedding-3-small` | Model `text-embedding-3-small`, version `1`, GlobalStandard, 1536 dimensions. Turns document chunks and questions into vectors. |
| Azure AI Search service | `morrowfield-search-<suffix>` | Basic tier, one replica, one partition. Stores the knowledge records and runs keyword, vector, hybrid, filtered, and semantic queries. Semantic ranker is on the free plan, and API access accepts both role-based access and API keys. |

The deployment names match the model names, which keeps configuration easy to read. The code passes the deployment name, so if you name a deployment differently, put that name in `appsettings.json`.

The course creates the search indexes itself. The script doesn't create any.

### Role assignments

The code never uses API keys. It signs in as you through `DefaultAzureCredential`, which picks up your Azure CLI sign-in. That's why your account gets these roles:

| Role | Scope | Why |
| --- | --- | --- |
| Search Service Contributor | Search service | Create and change the indexes. |
| Search Index Data Contributor | Search service | Upload, delete, and query records. |
| Cognitive Services OpenAI User | Foundry resource | Call the chat and embedding deployments. |

Role assignments can take a few minutes to take effect, so if a first call is refused with a 401 or 403, wait a bit and try again. Embedding calls can take noticeably longer than chat calls to be allowed. See [Troubleshooting](#troubleshooting).

## Resource names

The Foundry resource and the Search service need names that are unique across all of Azure, because their names become part of their web addresses. That's why their names end with a random suffix of six lowercase letters or digits, such as `o2p8e6`. Uppercase letters and symbols aren't allowed in these names. The resource group gets the same suffix, so you can tell which resource group belongs to which set.

The project and the deployments only need names that are unique within their parent, so they keep their plain names: `morrowfield-knowledge`, `gpt-5-mini`, and `text-embedding-3-small`.

The script stores the suffix as a tag on the resource group. When you run it again, it finds the resource group tagged `course=grounded-ai-dotnet` and reuses its suffix. To create a second, separate set, or to choose the suffix yourself, pass `-Suffix`.

## Cost

- **Azure AI Search Basic** is billed per hour for as long as the service exists, whether you use it or not. This is the main cost, so delete the resources when you're done with the course, or between study sessions if you take a long break.
- **Model deployments** are billed per token. The course sends only a few dozen small requests, so this usually adds up to cents.
- **Semantic ranker** on the free plan includes a monthly allowance of requests at no charge. When the allowance is used up, semantic queries return an error instead of costing money.

Check current prices on the [Azure AI Search pricing](https://azure.microsoft.com/pricing/details/search/) and [Azure OpenAI pricing](https://azure.microsoft.com/pricing/details/cognitive-services/openai-service/) pages.

## Cleaning up

Delete the resource group, then purge the Foundry resource. Use the region you passed to `-Location`:

```powershell
az group delete --name rg-morrowfield-<suffix> --yes
az cognitiveservices account purge --name morrowfield-foundry-<suffix> --resource-group rg-morrowfield-<suffix> --location <location>
```

The purge matters because a deleted Foundry resource is soft-deleted. For 48 hours, its name stays reserved, and creating a new resource with the same name fails, unless you purge it. The script prints both commands, with your names filled in, when it finishes.

## Troubleshooting

- **`ResourcesForSkuUnavailable` or `InsufficientResourcesAvailable` while creating the Search service.** The region is temporarily out of capacity for new Search services. The script retries every minute, up to 20 times. If it still fails, run it again with `-SearchLocation` set to another region, for example `.\setup\provision.ps1 -Location swedencentral -SearchLocation westeurope`. The rerun skips everything that's already in place and creates only the Search service in the other region. The code doesn't care that the two services are in different regions.
- **Quota errors while creating a deployment.** Your subscription doesn't have enough tokens-per-minute quota for that model in the region. Lower `-ChatCapacity` or `-EmbeddingCapacity`, or choose another region.
- **A name that's already taken.** Either someone else uses that name, or a Foundry resource you deleted earlier hasn't been purged yet. Purge it, or run the script with a different `-Suffix`.
- **More than one resource group tagged `course=grounded-ai-dotnet`.** The script can't tell which one to reuse. Pass the suffix of the one you want with `-Suffix`.
- **Embedding calls fail with `PermissionDenied` while chat calls already work.** Your **Cognitive Services OpenAI User** role covers both, but embedding calls through the `/openai/v1/` endpoint can take considerably longer to accept it. While testing this setup, it took about 30 to 40 minutes. Wait and try again. You don't need an extra role.
