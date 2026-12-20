# Lilt launch capacity plan

## What scales locally

After a verified model is installed, microphone capture, recognition, formatting, insertion and optional history run on the Windows PC. The model client only needs the network for an explicit download. An existing file can be imported offline. There is no shared inference queue. A million simultaneous local recordings imply zero server-side recognition jobs in this design.

The private Windows check exercises one temporary desktop profile. It rejects calls through the model HTTP client after installation. It does not disconnect Windows, measure traffic outside that client or simulate a million independent PCs. The public release, installer delivery, update service and any future accounts still need their own tests.

## Tara latency and GPU memory

The Windows app ran the [same test](../../backend/tests/Backend.Tests/TaraTests.cs) before and after enabling CUDA graphs on one RTX 4050 laptop. The app passed 278 checks on the new run. One worker served every timed sample, with 18 accelerated requests, no language probes and no model HTTP requests. Three-beam Accuracy used its usual decoder. A separate test cancelled a new worker during capture.

| Measurement | Original | With CUDA graphs |
| --- | ---: | ---: |
| First English session, including startup | 27.03 s | 21.05 s |
| Median of 16 warm Balanced Hinglish sessions | 4.26 s | 0.83 s |
| Range of warm sessions | 1.91–7.77 s | 0.55–1.26 s |
| Sum of warm sessions | 69.55 s | 13.76 s |
| Mixed-script edits in 191 reference words | 31 | 31 |
| Roman edits in the same set | 34 | 34 |

The fixture plays immediately, so these times include app work and exclude speaking time. In real use, Tara can load while the person speaks. First-use time varies with disk cache and device load. The English sample still had zero edits in 22 words and the Hindi sample had two in ten. These examples cannot predict accuracy on a new person's voice.

A [separate paired run](../../backend/tests/fixtures/verify_tara_cuda.py) loaded the model once and timed the two decoders directly on the same 16 public HiACC inputs. All 16 text results and review flags matched. Median time fell from 3.55 s to 0.87 s. Peak PyTorch GPU allocation rose from 3,209 to 3,361 MiB. After each of three idle periods it settled at 2,962 MiB allocated and 3,282 MiB reserved, including the weights and CUDA workspaces. These numbers exclude driver overhead and other applications. The check used a five-second buffer timeout for the test. The app uses 20 seconds and ends an idle worker after two minutes. Two more clips matched when the test forced graph capture to fail.

The Windows audio pipe now uses a maximum 64,000-byte scratch copy, down from 7,680,000 bytes for a two-minute take. The recording and the worker's input buffer are separate from that copy.

## Tara on public English, Hindi and Hinglish

A Windows laptop with an RTX 4050 Laptop GPU (6 GB) and 16 GB of system memory passed 270 checks in the [full Tara benchmark](../../backend/tests/Backend.Tests/TaraTests.cs). One local worker served all four output choices. The app recorded one model load, no language probes and no HTTP requests through the model client after installation. The benchmark used a temporary settings profile, public recordings and simulated microphone input. It did not capture the laptop user's voice.

| Public example | Word edits | Reference words |
| --- | ---: | ---: |
| English, whisper.cpp JFK | 0 | 22 |
| Hindi, one Google FLEURS clip | 2 | 10 |

The 16 HiACC clips below use the same added pauses and word scorer as the [previous paired comparison](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50532172315). The two earlier models ran on the Windows CI runner. Tara ran locally with CUDA on the laptop. This compares error counts for the same audio. Timings on different hardware are not directly comparable.

| Balanced output | Edits in 191 words | Zero-edit sentences |
| --- | ---: | ---: |
| AltSlate Q5 with 100 ms margins | 44 | 3 / 16 |
| Swift Q8 | 58 | 4 / 16 |
| Tara, mixed script | 31 | 3 / 16 |
| Tara, Roman rendering | 34 | 1 / 16 |

Compared with AltSlate, Tara's mixed script improved eight sentences, tied six and worsened two by edit count. Its Roman rendering improved eight, tied four and worsened four. Roman scores use local transliteration of the same recognized text. Alternate spellings can incur a word edit. The results support offering Tara as a choice and checking each person's speech before switching. They do not establish verbatim accuracy or a general population error rate.

The first English transcription took 27.0 seconds including worker startup on the rerun, after the weights were verified. A first-ever load on that machine took 81.2 seconds. The 16 subsequent Balanced Hinglish sessions took a median 4.26 seconds and a range of 1.91 to 7.77 seconds. The timed section includes the simulated setup session and recognition, excluding spoken duration. A separate Roman Accuracy pass ran outside these timings.

The [first Windows CPU run](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50536793396) recorded 0/22 English and 2/10 Hindi edits before it reached its 12-minute job limit. The [focused CPU run](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50538157588) passed 208 checks and tested both mixed script (3/13 edits) and Roman (1/6). Those two results took 113 and 123 seconds respectively. The full local benchmark now selects Tara through the host before the English sample so that switching languages does not accidentally evict a model loaded outside the app's selection flow.

## Hinglish with automatic stopping

The [initial Windows comparison](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50530992182) used eight [HiACC adult test](https://huggingface.co/datasets/Trelis/hiacc-adult-test-eval) clips. Each clip had 0.8 seconds of low-level background signal added at the start and 2.8 seconds at the end. This approximates time spent waiting for the microphone and automatic stopping. It cannot reproduce Bluetooth dropouts, clipping, room noise or a particular speaker.

| Pilot, same 86 words | Word edits | Zero-edit sentences | Total recognition time |
| --- | ---: | ---: | ---: |
| Existing AltSlate, Balanced | 26 | 2 / 8 | 90.3 s |
| AltSlate with 250 ms margins | 26 | 2 / 8 | 65.2 s |
| [Swift Q8](https://huggingface.co/anish2305/airnote-hinglish-stt-ggml), 250 ms margins | 25 | 1 / 8 | 34.5 s |
| [Apex Q5](https://huggingface.co/dedruck27/whisper-hindi2hinglish-apex-ggml), 250 ms margins | 23 | 1 / 8 | 189.0 s |

In the pilot, Swift improved three clips and worsened four compared with the existing model. Its shorter recognition time makes it practical to try on the same microphone take. Apex needed the fewest edits in aggregate but took over 23 seconds per short sentence on this runner. Lilt offers Swift as an optional second recognizer. Apex remains outside the catalog. These eight examples do not establish a universal winner.

The [follow-up Windows run](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50532172315) on [0a29bd7](https://github.com/AkhilBisht-oops/Lilt/commit/0a29bd73eee916b318bd154ff22f02992577b9d7) passed 300 checks with zero build errors or warnings. The comparison ran eight additional clips first, followed by the eight pilot clips. All sixteen are drawn from the same twenty-speaker test pool used in earlier work.

| Balanced on the same 16 clips | Additional group, 105 words | Pilot group, 86 words | Total edits, 191 words | Zero-edit sentences | Total recognition time |
| --- | ---: | ---: | ---: | ---: | ---: |
| Original AltSlate input | 90 | 26 | 116 | 3 / 16 | 162.5 s |
| AltSlate with 100 ms margins | 17 | 27 | 44 | 3 / 16 | 105.1 s |
| Optional Swift with 250 ms margins | 33 | 25 | 58 | 4 / 16 | 64.9 s |

**One severe failure accounts for the large aggregate change.** In clip 4 the original AltSlate path made 76 edits for a 13-word phrase. The updated path made one. Edits can exceed the reference length when the model invents extra text. Excluding that clip, AltSlate went from 40 to 43 edits across 178 words. Over all sixteen, four recordings improved, seven were unchanged and five got worse. Swift needed fewer edits than updated AltSlate on seven clips, the same on four and more on five. It made 21 edits on a 17-word phrase. Keep Hinglish experimental and compare representative phrases on the intended device before selecting a model. Continue to check text before sending it.

The [test](../../backend/tests/Backend.Tests/HinglishTests.cs) fed the untrimmed baseline to the speech engine and the other two paths through setup sample sessions with injected audio. It checked that the selected models worked without requests through the model client after installation. The script timed the recognition steps on a shared runner. Cache state and control flow differed, so timings are approximate. The test exercised recording, cancellation, disconnects and clearing through simulated input. It did not test physical earbuds, playback hardware or the interactive dialog on a user's PC.

## Hinglish sentence accuracy

[Windows run 50528672903](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50528672903) on [8915921](https://github.com/AkhilBisht-oops/Lilt/commit/8915921df180163dd8bf6b74e29f6c3a8181fae5) passed 270 backend checks. It compared the earlier and updated Balanced settings with the same verified AltSlate model and [20 public HiACC adult recordings](https://huggingface.co/datasets/Trelis/hiacc-adult-test-eval). Both versions saw the same audio. The first twelve speakers were used in the [decoding comparison](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50527799705). Eight additional speakers were reserved for this check.

| Recordings | Earlier word edits | Updated word edits | Zero edits before and after | Flagged for review |
| --- | ---: | ---: | ---: | ---: |
| Twelve comparison speakers | 25 / 128 | 23 / 128 | 3 / 12 | 3 |
| Eight additional speakers | 14 / 97 | 14 / 97 | 2 / 8 | 1 |
| All speakers | 39 / 225 | 37 / 225 | 5 / 20 | 4 |

Two recordings improved by one word each. Eighteen had the same edit count. The extra recordings show no improvement in word or sentence accuracy. Review helps catch suspect output, but eleven sentences with edits were unflagged. Continue to check names, numbers and mixed-language phrases. There is no evidence here of a general improvement on new voices.

The [ordered scorer](../../backend/tests/Backend.Tests/HinglishTests.cs) counts insertions, deletions and substitutions after case and punctuation normalization. It accepts listed Roman spellings of the Devanagari reference words, so a zero-edit match can differ in spelling or punctuation. References and spelling lists stay in the test project. The earlier word matches below measure a different quantity.

Median stop-to-text time was 5.17 seconds on this runner. The slowest sentence took 17.88 seconds. Balanced may do extra work for uncertain speech. Efficient skips those retries. A separate constructed recording of four clips separated by silence produced 8 edits across 49 words. The check also exercised offline language switching, the multilingual option and clearing temporary samples. The model client made zero request attempts after installation. This run used simulated input and cannot predict performance with a particular voice or headset.

## Hindi dictation with a quiet microphone

[Windows run 50525967649](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50525967649) on [076c440](https://github.com/AkhilBisht-oops/Lilt/commit/076c440a8a29fb1a22c75b983f6f6e03697f6f50) passed 278 backend checks. The app produced Devanagari output for all 18 [FLEURS Hindi](https://huggingface.co/datasets/google/fleurs/tree/main/data/hi_in) development clips. Scores include results held for review. An absent transcript counts as one deletion per reference word.

| Recordings | Earlier Hindi Base word edits | Updated word edits | Flagged for review |
| --- | ---: | ---: | ---: |
| Ten comparison recordings | 47 / 205 | 45 / 205 | 1 |
| Eight additional sentences | 23 / 127 | 14 / 127 | 1 |
| Total | 70 / 332 | 59 / 332 | 2 |

The first ten were used to choose the retry settings. The [initial comparison](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50513025573) completed the three Hindi Base variants before the experimental larger model hit its time limit. Adding silence on every clip left the aggregate word edits unchanged. The selective retry corrected two words on clip 2. Clip 9 still had 22 edits against 31 words and triggered review. Other mistakes can pass through without a warning.

The first of the eight additional clips exposed a failure in [the next check](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50525170682). Its signal fell below the old input threshold. In the final paired comparison the new quiet-input check recovered that sentence with two edits against 11 words and required review. This one clip accounts for all nine fewer edits in the additional group. The other seven had unchanged edit counts. The recordings include a case used for debugging, so these results cannot estimate population accuracy.

Median stop-to-text time was 7.86 seconds on the hosted CPU, with a maximum of 16.33 seconds. Retrying adds latency. A quieter copy of clip 3 had zero edits in 25 words, and the English sample had zero in 22. The model client made zero request attempts after installation. The tests used a simulated microphone. Real-world validation still requires ordinary conversational speech, different headsets, room noise and actual user hardware. See [Hindi model setup and behavior](../../backend/README.md#short-phrases-hindi-and-hinglish).

## Roman Hinglish on continuous speech

[Windows comparison](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50509967783) on [c59b521](https://github.com/AkhilBisht-oops/Lilt/commit/c59b52125186ab6dc43590c45d9f5e5bc7ba773b) used the same four clips from four speakers for each configuration. Each recording contained Hindi and English without a long quiet gap. No pauses were added. Results are for the hosted CPU.

| Configuration | Latin reference words matched | Selected Hindi words matched | Mean recognition time |
| --- | ---: | ---: | ---: |
| Multilingual Small with Tiny language detection, Balanced | 0 / 17 | 8 / 9 | 37.84 s |
| Roman Hinglish Q5, Balanced | 10 / 17 | 9 / 9 | 4.27 s |
| Roman Hinglish Q5, Accuracy | 11 / 17 | 9 / 9 | 20.83 s |

This comparison measures spelling in the desired output script. English terms written in Devanagari score as misses, even if the audio was understood correctly. The scorer accepts variants for common Hindi words, ignores word order and extra words, and excludes Hindi words outside its list. These are partial word matches. They cannot establish overall accuracy. Balanced kept the shorter window because full context added one match at nearly five times the elapsed time. One of the four clips lost every expected Latin spelling in both Roman modes.

[Windows app verification](https://github.com/AkhilBisht-oops/Lilt/actions/runs/50511254756) on [55e9ee9](https://github.com/AkhilBisht-oops/Lilt/commit/55e9ee9277da43a16322d926001512621593e7f8) passed 201 backend checks. It used the production Windows host, a simulated microphone and the [HiACC adult test split](https://huggingface.co/datasets/Trelis/hiacc-adult-test-eval). See [the scorer and fixture notes](../../backend/README.md#roman-hinglish-model-credits-and-checks). The model and clips were verified by digest.

| Roman Hinglish in Balanced | Latin words matched | Selected Hindi words matched | Clips with a match in each language | Mean stop-to-text |
| --- | ---: | ---: | ---: | ---: |
| Four comparison speakers | 10 / 17 | 9 / 9 | 3 / 4 | 4.27 s |
| Eight additional speakers | 32 / 37 | 28 / 30 | 8 / 8 | 4.60 s |

The scorer found no consecutively repeated spans of three or more words. Each clip produced Roman text. The model client recorded zero attempted requests after installation, including while reopening the profile, restoring separate Hindi and Hinglish selections and importing the original file. The setup sample left no saved history or inserted text. Local reset removed all installed models and preserved the source file. The updater preserved a customized launcher on a copy of the previous source.

Keep this model optional and experimental. The eight additional clips were held out from the comparison of settings. They were short utterances, one per speaker, with at least two words in each script. This check gives no estimate for long dictation, spelling of names, noisy rooms, physical earbuds or the performance of an individual PC. Before a wider beta, check those cases and measure complete transcripts against independent human references.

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
| Hindi Base or Hinglish Swift, 81.8 MB each | 81.8 TB | 7.6 Gbit/s | 181.8 Gbit/s |
| 80% Tiny and 20% Small | 159.76 TB | 14.8 Gbit/s | 355.0 Gbit/s |
| Tara weights, 3,090 MB (runtime excluded) | 3,090 TB | 286.1 Gbit/s | 6,866.7 Gbit/s |
| Roman Hinglish Q5, 175.2 MB | 175.2 TB | 16.2 Gbit/s | 389.3 Gbit/s |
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
