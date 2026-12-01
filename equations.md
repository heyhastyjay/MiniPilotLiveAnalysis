# Equations used in the live analysis

These are the formulas in `live/Trend.cs` and `live/index.html` that turn the raw logs into the injection table, the carbon conversion, and the carbon balance. A number that is typed on Calibration or Inputs is an input to these formulas. The constants below are the ones the program itself uses.

---

## Log header names

Each channel has one name, the name on the charts. The other columns are the headers in the two SpecView files that name is read from.

| Name | *.LOG column | livelog.csv column |
| --- | --- | --- |
| Reactor Temp | Loop1.Process Value | L1PV |
| Reactor Pressure | Loop4.Process Value | L4PV |
| Inlet Brooks N2 | AIs-.Module5 Inp2 | Flow1 |
| Inlet Brooks H2 | AIs-.Module5 Inp1 | Flow2 |

---

## 1. Injection clock

TotalChrom stores the acquisition time in UTC. The table shows Eastern Standard Time.

```
t_EST = t_UTC − 5 × 3600
```

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `t_EST` | Injection time written on the table | seconds since 1970-01-01, then shown as `yyyy-MM-dd HH:mm:ss` |
| `t_UTC` | Acquisition time read from the TotalChrom file | seconds since 1970-01-01 |
| `5` | Hours subtracted to go from UTC to EST. The shift is fixed. It does not follow daylight saving time. | hours |
| `3600` | Seconds in one hour | seconds / hour |
| `5 × 3600` | The same shift as one number, 18000 | seconds |

---

## 2. Gas percent from the calibration curve

The calibration page stores a line with peak area on the y axis and gas percent on the x axis: `area = m × gas% + b`. Solving for the gas percent:

```
gas% = (area − b) / m
```

This is applied separately to H2, CO, CO2, and CH4. The four percents are not scaled so that they add to 100.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `gas%` | Mole percent of that gas in the product, from the calibration line | mol% |
| `area` | Largest peak area found for that gas name in the TotalChrom file. An area is kept only when it is at least 100 and at most 1×10⁹. | counts |
| `b` | Intercept of that gas’s calibration line. If no intercept is typed, this is 0. | counts |
| `m` | Slope of that gas’s calibration line. A missing or zero slope leaves the cell as peak area instead of mol%. | counts / mol% |
| `100` | Smallest peak area accepted | counts |
| `1×10⁹` | Largest peak area accepted | counts |

---

## 3. Median of the product-gas meter

For each injection, Cole-Parmer samples from 30 seconds before the injection to 30 seconds after it are collected. With at least 10 samples, pressure, temperature, volumetric flow, and mass flow are each the median. The list is sorted, then:

Odd count:

```
median = x[(n + 1) / 2]
```

Even count:

```
median = (x[n / 2] + x[n / 2 + 1]) / 2
```

using 1-based positions in the sorted list. Fewer than 10 samples leaves those four cells blank.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `median` | Middle value of the window. Pressure, temperature, volumetric flow, and mass flow each get their own median. | psia for pressure, °C for temperature, LPM for volumetric flow, SLPM (nitrogen equivalent) for mass flow |
| `x` | Sorted samples in the window | same as the median for that channel |
| `n` | Number of samples in the window | count |
| `2` | Splits an even list into the two central samples, and averages them | — |
| `30` | Half-width of the window around the injection time | seconds |
| `10` | Minimum sample count. Below this, the four meter cells stay blank. | count |

---

## 4. Brooks inlet flow

The Brooks meter is calibrated for one gas. For a mixture, the logged SCCM is multiplied by K.

```
SCCM_adjusted = SCCM_logged × K
```

Inlet Brooks N2 uses the nitrogen-plate K. Inlet Brooks H2 uses the hydrogen-plate K. A logged reading below 0, or 9000 or higher, is dropped and is not multiplied. The two adjusted readings are then added. The results table column **Inlet Brooks** is that sum at the gas-left-reactor time (equation 5). A blank meter is left out of the sum. If both are blank, the cell is blank.

```
SCCM_inlet = SCCM_N2 × K_N2 + SCCM_H2 × K_H2
```

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `SCCM_adjusted` | Flow after the mixture factor | SCCM (standard cubic centimeters per minute) |
| `SCCM_logged` | What the Brooks channel logged, before K | SCCM |
| `K` | Mixture factor for that plate, from the formula below, at that sample’s time | — |
| `0` | Readings below this are treated as blank | SCCM |
| `9000` | Readings at or above this are treated as blank | SCCM |

K is 100 divided by the sum of (each gas’s mol% divided by that gas’s sensor factor).

```
K = 100 / (H2 / f_H2 + CO / f_CO + CO2 / f_CO2 + CH4 / f_CH4 + N2 / f_N2)
```

A term is left out when that gas’s mol% is 0. If every measured gas is 0, or the denominator is 0, K is 1 and the logged reading is left as-is.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `K` | Mixture factor for one Brooks plate. Dimensionless. | — |
| `100` | Full scale of the mole-percent sum in the Brooks mixture formula | mol% |
| `H2`, `CO`, `CO2`, `CH4`, `N2` | Product-gas mole percents at the time of that flow sample. H2, CO, CO2, and CH4 come from equation 2. | mol% |
| `f_H2`, `f_CO`, `f_CO2`, `f_CH4`, `f_N2` | Sensor factor for that gas on that plate. Listed in the tables below. | — |
| `1` | K used when there is no composition, or the denominator is 0 | — |

Two plates. Inlet Brooks N2 uses the nitrogen-plate factors. Inlet Brooks H2 uses the hydrogen-plate factors.

Nitrogen plate (Inlet Brooks N2):

| Gas | Factor | What it is | Units |
| --- | --- | --- | --- |
| Hydrogen | 1.008 | Sensor factor for H2 on the nitrogen plate | — |
| Carbon monoxide | 0.995 | Sensor factor for CO on the nitrogen plate | — |
| Carbon dioxide | 0.773 | Sensor factor for CO2 on the nitrogen plate | — |
| Methane | 0.763 | Sensor factor for CH4 on the nitrogen plate | — |
| Nitrogen | 1.000 | Sensor factor for N2 on the nitrogen plate. The plate’s calibration gas, so the factor is 1. | — |

Hydrogen plate (Inlet Brooks H2):

| Gas | Factor | What it is | Units |
| --- | --- | --- | --- |
| Hydrogen | 1.000 | Sensor factor for H2 on the hydrogen plate. The plate’s calibration gas, so the factor is 1. | — |
| Carbon monoxide | 0.987 | Sensor factor for CO on the hydrogen plate | — |
| Carbon dioxide | 0.767 | Sensor factor for CO2 on the hydrogen plate | — |
| Methane | 0.757 | Sensor factor for CH4 on the hydrogen plate | — |
| Nitrogen | 0.992 | Sensor factor for N2 on the hydrogen plate | — |

The composition used for K is not a single value for the whole run. Between two injections the four mol% values ease from one injection to the next, and K is recalculated at each inlet sample. Before the first injection, the first injection’s composition is used. After the last injection, the last injection’s composition is held.

The blend is a smoothstep, so it leaves each injection at a flat slope and moves in the middle of the gap.

```
u = (t − t_lo) / (t_hi − t_lo)
u_smooth = u × u × (3 − 2 × u)
gas% = gas%_lo + (gas%_hi − gas%_lo) × u_smooth
```

The same blend is applied to H2, CO, CO2, and CH4. If the two injection times are equal, `u` is taken as 1 and the later composition is used.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `u` | Fraction of the way from the earlier injection to the later one, before smoothing | — |
| `u_smooth` | Same fraction after smoothstep. 0 at the earlier injection, 1 at the later one. | — |
| `t` | Time of the SpecView sample being corrected | seconds |
| `t_lo` | Time of the earlier injection | seconds |
| `t_hi` | Time of the later injection | seconds |
| `gas%` | Blended mole percent used in K at time `t` | mol% |
| `gas%_lo` | That gas’s mol% at the earlier injection | mol% |
| `gas%_hi` | That gas’s mol% at the later injection | mol% |
| `3` | Smoothstep coefficient | — |
| `2` | Smoothstep coefficient | — |

---

## 5. Transit time from the reactor to the GC

The volume from the end of the reactor to the GC detector is 1 L. Transit time uses the product-gas volumetric flow (the median from equation 3).

```
t_transit = 1 / Q_vol
t_left = t_injection − round(t_transit × 60)
```

Reactor Temp, Reactor Pressure, and both Brooks inlets at exit are the nearest SpecView sample to `t_left`. If that sample is more than 30 seconds away, those cells stay blank. A blank or zero volumetric flow leaves the whole exit set blank. The columns labeled at the injection time stay at the injection time.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `t_transit` | How long the gas spends between the reactor outlet and the detector | minutes |
| `1` | Dead volume from the end of the reactor to the GC detector. The gas passes the back pressure regulator and the Cole-Parmer meter on the way. | L |
| `Q_vol` | Product-gas volumetric flow, the median in the ±30 s window | LPM (liters per minute) |
| `t_left` | Time the gas that reached the detector left the reactor, rounded to the nearest second | seconds |
| `t_injection` | Injection time from equation 1 | seconds |
| `60` | Seconds in one minute. Turns the transit time into seconds before rounding. | seconds / minute |
| `30` | A SpecView sample farther than this from `t_left` is not used | seconds |

---

## 6. Feed carbon and carbon out

Feed carbon is the carbon-bearing fraction of the feed typed on Inputs. Hydrogen and nitrogen in the feed are not part of it. Each of CO, CO2, and CH4 carries one carbon atom, so adding their mole percents counts carbon atoms.

```
y_feed = (CO_feed + CO2_feed + CH4_feed) / 100
```

Carbon out is the same sum on the product gas, left in mol%. A missing peak counts as 0. If none of the three product peaks could be read, carbon out stays blank.

```
y_carbon = CO_out + CO2_out + CH4_out
```

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `y_feed` | Mole fraction of carbon atoms in the feed | mol carbon / mol feed |
| `CO_feed`, `CO2_feed`, `CH4_feed` | Feed composition typed on Inputs | mol% |
| `100` | Converts mol% to a mole fraction | mol% |
| `y_carbon` | Carbon atoms in the product gas, still in mol% | mol% |
| `CO_out`, `CO2_out`, `CH4_out` | Product-gas mole percents from equation 2 | mol% |

---

## 7. Carbon conversion

The inlet flow is the adjusted inlet mass flow from equation 4, converted from SCCM to SLPM so it matches the outlet meter. Outlet flow is the product-gas mass flow (nitrogen equivalent) at the injection. K is not applied again. No leak is subtracted.

```
F_in = F_in_SCCM / 1000
X = 100 × (F_in × y_feed − F_out × y_carbon / 100) / (F_in × y_feed)
```

A blank adjusted inlet, a blank outlet mass flow, or a feed with no carbon leaves the conversion blank.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `X` | Carbon conversion | % |
| `100` | The leading 100 turns the fraction into a percent. The 100 under `y_carbon` turns mol% into a mole fraction. | — for the leading 100; mol% for the divisor |
| `F_in` | Adjusted inlet mass flow at exit, in the same flow unit as the outlet meter | SLPM |
| `F_in_SCCM` | Adjusted inlet mass flow at exit, Inlet Brooks N2 after K plus Inlet Brooks H2 after K | SCCM |
| `1000` | SCCM in one SLPM | SCCM / SLPM |
| `y_feed` | Feed carbon mole fraction from equation 6 | mol carbon / mol feed |
| `F_out` | Product-gas mass flow at the injection, nitrogen equivalent, the median from equation 3 | SLPM |
| `y_carbon` | Carbon out from equation 6 | mol% |
| `F_in × y_feed` | Carbon atoms entering, in SLPM | SLPM of carbon |
| `F_out × y_carbon / 100` | Carbon atoms leaving, in SLPM | SLPM of carbon |

---

## 8. Carbon balance

The balance chart plots carbon in and carbon out in SCCM of carbon, so the two lines share one axis. Carbon in uses the adjusted inlet in SCCM. Carbon out converts the outlet meter from SLPM and the carbon-out mol% into that same SCCM.

```
C_in = F_in_SCCM × y_feed
C_out = F_out × 10 × y_carbon
gap = C_in − C_out
```

`10` is `1000 / 100`: 1000 SCCM per SLPM, divided by 100 mol% per mole fraction. So `F_out × 10 × y_carbon` is the same quantity as `F_out_SCCM × (y_carbon / 100)`.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `C_in` | Carbon atoms entering | SCCM of carbon |
| `F_in_SCCM` | Adjusted inlet mass flow. The balance prefers the at-exit sum of both Brooks meters. If that cell is blank it uses the sum of the two injection-time readings. | SCCM |
| `y_feed` | Feed carbon mole fraction from equation 6 | mol carbon / mol feed |
| `C_out` | Carbon atoms leaving | SCCM of carbon |
| `F_out` | Product-gas mass flow | SLPM |
| `10` | `1000 SCCM/SLPM ÷ 100 mol%`. Turns SLPM × mol% into SCCM of carbon. | SCCM / (SLPM · mol%) |
| `y_carbon` | Carbon out | mol% |
| `gap` | Carbon in minus carbon out, shown on the balance readout | SCCM of carbon |

---

## 9. Straight line on the carbon-conversion chart

Points are grouped by adjusted inlet mass flow into one, two, or three bands. Two bands are the low flow and the high flow. Three bands add a middle flow. The bands are chosen again from the points on the chart every time those points are redrawn, including after a change to the calibration curve, the feed gas, or the Brooks K values.

The points are sorted by adjusted inlet mass flow. A two-band split and a three-band split are both tried. Each candidate is the split with the smallest within-band sum of squared deviations from that band’s mean, and every band in the candidate has at least two points. A candidate is kept only when every cut has a gap of at least 80 SCCM between the highest flow on the low side and the lowest flow on the high side. The chart uses the candidate with more bands. If neither candidate has that gap, all of the points stay in one band. Each band is named by its median flow, rounded to the nearest 10 SCCM.

Each band with at least two points gets an ordinary least-squares line. Temperature is x. Carbon conversion is y.

```
m = (n × Σ(x y) − Σx × Σy) / (n × Σ(x²) − (Σx)²)
b = (Σy − m × Σx) / n
y = m x + b
```

The line is drawn from the lowest temperature in that group to the highest. A denominator within 1×10⁻⁹ of zero means the temperatures do not vary, and that group gets no line.

| Symbol or number | What it is | Units |
| --- | --- | --- |
| `y` | Carbon conversion on the fitted line | % |
| `x` | Reactor Temp at exit | °C |
| `m` | Slope of the fitted line | % / °C |
| `b` | Intercept of the fitted line, the conversion the line gives at 0 °C | % |
| `n` | Number of injections in that flow group | count |
| `Σx` | Sum of the exit temperatures in the group | °C |
| `Σy` | Sum of the carbon conversions in the group | % |
| `Σ(x y)` | Sum of temperature times conversion | °C · % |
| `Σ(x²)` | Sum of temperature squared | °C² |
| `3` | Most flow bands on the chart. Two bands when the flows separate into low and high. Three when a middle band is also separate. | count |
| `80` | Smallest gap between the highest flow in one band and the lowest flow in the next band | SCCM |
| `10` | A band is named by its median flow, round(SCCM / 10) × 10 | SCCM |
| `2` | A group needs at least this many points before a line is fit | count |
| `1×10⁻⁹` | Below this absolute denominator, the fit is skipped | °C² |
