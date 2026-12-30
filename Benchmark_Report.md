# Nothing OS File Explorer vs Windows File Explorer — Benchmark Report

- **Date:** 2026-12-30 21:50:58
- **Machine:** MILADBAHMANYAR (16 logical cores, OS Microsoft Windows NT 10.0.26300.0)
- **Methodology:** Windows UI Automation (True TTI), 1 Warm-up + 4 Measured Runs, Isolated Execution

## Side-by-Side Comparison (Median & Average)

| Test Scenario | Windows Explorer (Median / Avg) | Nothing Explorer (Median / Avg) | Speedup / Savings % |
| :--- | :---: | :---: | :---: |
| **1. Launch to Interactive** | 898.4 ms / 904.1 ms | 369.6 ms / 368.7 ms | **+58.9% faster/leaner** |
| **2. Heavy 10,000-File Load** | 942.4 ms / 947.8 ms | 332.4 ms / 336.4 ms | **+64.7% faster/leaner** |
| **3. Deep Search (25,000 Files)** | 2035.0 ms / 2032.3 ms | 521.6 ms / 523.3 ms | **+74.4% faster/leaner** |
| **4. RAM Footprint Delta (3 Tabs/Wins)** | 562.2 MB / 562.1 MB | 201.0 MB / 196.8 MB | **+64.2% faster/leaner** |
| **5. Rapid Back Navigation (Alt+Left ×2)** | 420.8 ms / 422.1 ms | 15500.6 ms / 15523.3 ms | **-3583.3%** |

## Overall Weighted Performance Score (0–100)

- **Weights:** 30% Launch · 25% 10K Load · 20% Deep Search · 15% RAM Efficiency · 10% Back Navigation
- **Windows File Explorer:** `41.6 / 100`
- **Nothing OS File Explorer:** `90.3 / 100`

## Final Verdict

**Winner: Nothing OS File Explorer** (48.6 point lead overall).
