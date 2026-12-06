<#
.SYNOPSIS
  Scores related posts, BM25 against hybrid, on the labeled Arabic and English sample (eval/corpus.json).
.DESCRIPTION
  Needs a disposable OpenSearch (not one with data you keep: the test makes and deletes its own index prefix) and an
  Ollama with the embedding model:
      docker run -d -p 11434:11434 -v ollama-search:/root/.ollama ollama/ollama
      docker exec <container> ollama pull bge-m3
  Prints P@2 (how many of the two best related posts are of the post's topic), MRR and how often the first one is, for
  both modes, and the kNN scores that separate a topic from the rest (to choose Search:MinVectorScore).
.EXAMPLE
  ./eval/Run-Eval.ps1 -OpenSearch http://localhost:9200 -Ollama http://localhost:11434
#>
param(
    [Parameter(Mandatory)] [string] $OpenSearch,
    [string] $Ollama = 'http://localhost:11434',
    [string] $Model = 'bge-m3'
)
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path ([IO.Path]::GetTempPath()) 'search-eval.txt'
Remove-Item $out -ErrorAction SilentlyContinue
$env:SEARCH_TEST_OPENSEARCH = $OpenSearch
$env:SEARCH_TEST_OLLAMA = $Ollama
$env:SEARCH_TEST_OLLAMA_MODEL = $Model
$env:SEARCH_EVAL_OUT = $out
dotnet test (Join-Path $root 'tests/WebApi.Modules.Search.IntegrationTests') --filter 'FullyQualifiedName~RelatedEvalTests'
if (Test-Path $out) { Get-Content $out }
