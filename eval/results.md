# Last scored run (bge-m3 via Ollama 0.9.0, OpenSearch 3.9, MinVectorScore 0)

```
Model bge-m3, 36 posts, P@2 / MRR / posts with a relevant one first

bm25    P@2 0.153   MRR 0.326   first 9/36
hybrid  P@2 0.361   MRR 0.619   first 15/36

kNN score, same topic:      min 0.700  mean 0.760
kNN score, different topic: max 0.761  mean 0.713
Suggested Search:MinVectorScore: 0.73 (between the two)
```

The scores of same-topic and different-topic pairs overlap (0.70 to 0.76), so a score cutoff cannot separate them cleanly with this model; `Search:MinVectorScore` stays 0 and rank fusion does the work.
