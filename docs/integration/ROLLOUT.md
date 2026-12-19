# Lilt launch capacity plan

## What scales locally

After a verified model is installed, microphone capture, recognition, formatting, insertion and optional history run on the Windows PC. The model client only needs the network for an explicit download. An existing file can be imported offline. There is no shared inference queue. A million simultaneous local recordings imply zero server-side recognition jobs in this design.

The private Windows check exercises one temporary desktop profile. It rejects calls through the model HTTP client after installation. It does not disconnect Windows, measure traffic outside that client or simulate a million independent PCs. The public release, installer delivery, update service and any future accounts still need their own tests.

## Hindi follow-up

[Windows run 50507517924](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50507517924) on [515cf2b](https://github.com/AkhilBisht-oops/Lilt/commit/515cf2b85babef010ef60e3d5e4d94d966a8c8f7) passed 240 checks, including opt-in installation, language changes across restart, playback, offline model client checks and local reset. The six shared Hindi clips were used during model selection. Both models used full-context decoding with Balanced selected.

| Hindi playback on the same Windows runner | Original two recordings | Six shared recordings | Mean stop-to-text for six |
| --- | ---: | ---: | ---: |
| Hindi Base · Collabora Q8 | 6 / 20 edits | 13 / 101 edits | 4.30 s |
| Whisper Small · multilingual | 13 / 20 edits | 49 / 101 edits | 14.77 s |

Hindi Base recorded 34 edits across 104 reference words on four additional clips, including 22 edits in 31 words on clip 9. Across all ten clips it recorded 47 edits in 205 words. Neither model produced a repeated sequence of three or more words in these checks. The separate Tiny English check had zero normalized edits on the 22-word sample. The specialist applies to Hindi only. The bilingual comparison below is from the earlier build.

Hindi remains experimental. Next, investigate the difficult clip and evaluate a separate set of natural utterances across speakers, room noise and headsets. Keep edits, repetitions and response time separate. No physical microphones or simultaneous users were tested here.

## Earlier Windows check

[Run 50503072697](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50503072697) on [d55ae3d](https://github.com/AkhilBisht-oops/Lilt/commit/d55ae3dcef0ae09d83b412a7c9f906955905aa0f) passed 226 checks. The model HTTP client recorded zero request attempts after installation while each model was used. The launcher upgrade was exercised on a separate source export. The run used public or synthetic speech. These are stop-to-text times on a hosted Windows CPU. They do not predict another PC's latency.

| Input | Configuration | Time after stop | Word edits |
| --- | --- | ---: | ---: |
| English synthetic “dictation” phrase | Small, Accuracy, warm | 12.855 s | 0 / 8 |
| Same phrase | Small, Balanced, warm | 2.967 s | 0 / 8 |
| English synthetic “equation” phrase | Small, Accuracy, warm | 12.734 s | 0 / 8 |
| Same phrase | Small, Balanced, warm | 2.973 s | 0 / 8 |
| Two Hindi speakers reading the same sentence | Small, Accuracy | 16.3–16.5 s | 13 / 20 |
| Same speakers | Small, Balanced | 6.4–6.5 s | 20 / 20 |
| Same speakers | Turbo Q5, Balanced | 23.1–28.9 s | 11 / 20 |
| Hindi joined to synthetic English with silence | Small, Balanced with Tiny installed | 11.8 s | 7 / 18 |
| Same joined audio | Turbo Q5, Balanced with Tiny installed | 44.0 s | 6 / 18 |

**Release recommendation.** Continue private English testing with Small and Balanced. Keep Hindi and Hinglish experimental. Small in Balanced mode repeated words on a Hindi clip. The Hindi tests require recognizable script and a relative improvement on Turbo. These checks allow substantial errors. Both mixed runs kept the languages in order. The fixture includes a deliberate pause and cannot establish conversational code-switching quality.

Before widening language support, compare representative speakers and devices in each language with held-out natural phrases. Report word edits and character edits, track repetitions, distinguish English spellings of proper names from lost content, and measure median and 95th-percentile latency on each hardware tier. The [FLEURS](https://huggingface.co/datasets/google/fleurs/tree/main/data/hi_in) test is too small for a population estimate. No speech or transcripts from a user's PC were used.

## Illustrative traffic for one million installs

Assume one complete model per PC, decimal MB and TB, no installer, no protocol overhead and no retries. Use the displayed file sizes. The table shows aggregate delivery across download servers and caches.

| First model | Data | Average over 24 hours | Average over 1 hour |
| --- | ---: | ---: | ---: |
| Tiny, 77.7 MB | 77.7 TB | 7.2 Gbit/s | 172.7 Gbit/s |
| Hindi Base, 81.8 MB | 81.8 TB | 7.6 Gbit/s | 181.8 Gbit/s |
| 80% Tiny and 20% Small | 159.76 TB | 14.8 Gbit/s | 355.0 Gbit/s |
| Small, 488 MB | 488 TB | 45.2 Gbit/s | 1,084.4 Gbit/s |
| Turbo Q5, 574 MB | 574 TB | 53.1 Gbit/s | 1,275.6 Gbit/s |

Multiply installs by bytes per download and by the expected number of full download equivalents per successful installation. Multiply by eight and divide by seconds to estimate bit rate. A 10% retry overhead takes the mixed example to 175.736 TB. At a hypothetical 95% byte cache hit rate the origin would supply about 8.8 TB. Users still download the full 175.736 TB from the distribution network. Add installer traffic, updates, cold caches and geographic peaks separately.

## Before opening public access

1. Keep the private repository private. Prepare a signed versioned installer, verify distribution rights and publish checksums. Keep local import and an offline launch path. Retain the previous working build for rollback.
2. The development client downloads from a public model host. Confirm distribution capacity and terms before a launch. For a large rollout use an approved versioned origin and regional caches with tested capacity. Keep model verification in the client. Support resumable downloads, limited retries with jitter and recovery after interruption or low disk space.
3. Test only infrastructure under project control or explicitly approved for testing. Use inert files of the same sizes on staging. Start with a small group, then vary peak starts, cache misses, slow connections, disconnects and failing regions. Measure completion, throttling, transfer time percentiles, bytes, origin traffic and costs. Verify a prior model survives a failed replacement. Never generate load against the current external model host.
4. Start with consenting beta users across different CPUs, memory sizes, microphones and languages. Compare first and repeat stop-to-text times, word edits and missing words on agreed sample phrases. Verify dictation after disconnecting from the internet. Keep audio and transcripts private. Collect only opt-in aggregate results.
5. Agree on a cost ceiling and release thresholds before scaling. Suggested stages are 100, 1,000, 10,000 and 100,000 installs before wider rollout. Pause for integrity failures, increased crashes, download errors, latency regressions or a budget overrun. Stage updates over time.
6. If accounts, payments or cloud assistant features are introduced, size and test each service independently. Keep offline dictation available during service outages.
