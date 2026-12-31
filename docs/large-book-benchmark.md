# Large-book benchmark

This synthetic benchmark measures one book as it grows to 10,000 mixed trades: booking,
the trade list and risk. Each request goes over HTTP through the ordinary API and
database, with authorization and historical context as in normal use
([D657](decisions.md#d657--the-swaps-of-a-book-are-read-together)). It says how this
release behaves on the machine named below. It does not qualify an installation.

## Run it

```bash
python3 tools/run_preview.py --pg-bin PG_BIN --dotnet DOTNET --large-book-benchmark --output /tmp/large-book.json
```

It starts its own disposable database and a Release build of the API, and removes both at
the end. `--large-book-sizes 500 2000` measures other sizes. The report is written after
every size, so a run that is stopped keeps the sizes it finished. Most of the time goes
into booking.

To judge an installation, run it on that installation's own hardware, at its own number of
trades. Then repeat the reads that matter there on a copy of its own data.

## What is measured

| Trades in the book | Share | Economic terms |
| --- | ---: | --- |
| Futures | two thirds | One of the example's contracts, in lots of 1 to 7 |
| One-month financial swaps | two ninths | Each has its own fixed price, so each is a contract of its own |
| Three-month heat-rate swaps | one ninth | Each has its own spread, so each is a contract of its own |

At each size there is one unmeasured pass, then five of each read, by one client:

- **Trade list:** every position of the book, valued at the 18 December 2020 close. It is
  read as one page and as the stream the screen uses, and both must hold the same rows.
- **Risk:** the catalog of choices, one factor by book, one factor by position, and as many
  factors as one request admits. Each factor is shocked up and down, so a run values the
  book under one base scenario and two for each factor.
- **Booking:** four clients at once while the book grows, then ten trades of each kind by
  one client.

Every position must have a value, and every risk run must include every position. A read
the application refuses is reported as refused, never as a time.

## Results

Measured on 31 December 2026 on branch `claude/elegant-gates-rjnjea` with nothing else
running: x86-64 Linux container, 4 logical processors, 15.7 GiB of memory, PostgreSQL
19.0, .NET SDK 10.0.402, Release build. Client, API and database shared the machine.
Reads and bookings by one client are medians, of five and of ten.

| | 1,000 trades | 5,000 trades | 10,000 trades |
| --- | ---: | ---: | ---: |
| Different contracts in the book | 342 | 1,685 | 3,362 |
| Trade list, one page | 1.9 s | 7.3 s | 13.7 s |
| Trade list as a stream, first rows | 0.8 s | 1.9 s | 3.4 s |
| Trade list as a stream, all rows | 2.0 s | 7.4 s | 14.2 s |
| Risk, catalog of choices | 1.8 s | 6.6 s | 12.9 s |
| Risk, 1 factor by book, 3 scenarios | 1.9 s | 6.8 s | 14.1 s |
| Risk, 1 factor by position, 3 scenarios | 1.9 s | 7.6 s | 14.6 s |
| Risk, 61 factors by book, 123 scenarios | 1.9 s | 7.5 s | 14.7 s |
| Valuations in the 61-factor run | 3,868 | 18,681 | 37,162 |
| Booking a future, one client | 68 ms | 64 ms | 63 ms |
| Booking a one-month swap, one client | 676 ms | 653 ms | 633 ms |
| Booking a three-month swap, one client | 745 ms | 735 ms | 716 ms |
| Trades booked per second, four clients | 6.7 | 6.5 | 6.7 |
| Highest memory of the API | 802 MiB | 1,536 MiB | 2,200 MiB |

- **Time grows in step with the number of different swaps.** Most of it is reading and
  checking their retained terms, not pricing: 61 factors cost little more than one.
- **10,000 of these trades is about the limit of a single request on this machine.** A
  request has 15 seconds by default (`requestSeconds`). The slowest page took 14.0 seconds
  and the slowest risk run 15.4, which includes receiving the answer. The screens read the
  list and risk over a stream that allows 60 seconds. A slower machine, or a book with more
  swaps in it, reaches either limit sooner.
- **Booking does not slow as the book grows**, but bookings take turns: four clients
  together book the mix less than twice as fast as one client does.
- **Before this change**, on the same machine, 265 mixed trades took 8 seconds to list and
  about 600 reached the 15-second limit.

## What this does not show

- **Your trades.** Physical power, gas, crude, LNG, options and storage are not in the mix.
  A power purchase with years of hourly delivery costs far more than one trade here: see
  the [stream benchmark](verification.md).
- **Several people at once.** One client reads at a time, and nobody books while it reads.
- **The daily close.** It values a book by the same code as risk, over the factors of its
  own definition. Its scheduled job, which also publishes the result, is not measured.
- **A network.** Client, API and database share one machine.
- **More than 10,000 trades.** A workspace admits 100,000 (D534).
- **The page itself.** The time a browser takes to draw the rows is not included.
