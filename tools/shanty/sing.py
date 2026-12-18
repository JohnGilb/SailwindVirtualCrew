"""Offline singing prototype: the crew's Animalese letter samples, sung from a score or a small text file.

    .venv/Scripts/python sing.py [songs/twinkle.txt | score.mxl | score.musicxml]      see requirements.txt

Writes WAVs to out/ and checks their pitch. Singing is pitch-synchronous overlap-add: one pitch period of a letter at a
time, so a vowel lasts as long as its note and the pitch moves without moving the timbre. The timbre is the sailor's
speaking rate (octave + root in VoiceProfile). Every sample in the "light" voice is voiced at C3 (130.8 Hz), which is what
makes the tuning exact.
"""
import functools, glob, os, sys, wave
import numpy as np, av
import score, words

SR = 44100
C3 = 130.81
T = SR / C3                      # samples in one pitch period of a letter sample
HERE = os.path.dirname(os.path.abspath(__file__))
BANK = os.path.join(HERE, '..', '..', 'audio', 'Animalese', 'light')
OUT = os.path.join(HERE, 'out')
VOWELS = 'aeiou'
# Unvoiced consonants are copied as recorded, up to where their own vowel begins (seconds of sample).
UNVOICED = {'S': .1, 'Z': .07, 's': .11, 'f': .12, 'h': .045, 't': .05, 'k': .075, 'p': .045, 'c': .08}
UNVOICED_PEAK = {'S': .24, 'Z': .12, 's': .22, 'f': .2, 'h': .14, 't': .28, 'k': .32, 'p': .28, 'c': .25}
MADE_FROM = {'S': ('s', .55), 'Z': ('s', .85), 'D': ('d', 1)}
VOICED_LENGTH = {'D': .04, 'j': .07, 'b': .055, 'd': .055, 'g': .06, 'w': .08, 'y': .06, 'm': .08, 'n': .08, 'l': .07, 'r': .07, 'v': .07}
SUSTAINED = 'mnlrvy'             # steady enough to hold; the others move through the sample


def load(letter):
    path = glob.glob(os.path.join(BANK, letter + '.*'))[0]
    resample, parts = av.AudioResampler('fltp', 'mono', SR), []
    with av.open(path) as f:
        for frame in f.decode(audio=0):
            parts += resample.resample(frame)
    parts += resample.resample(None)
    return np.concatenate([p.to_ndarray()[0] for p in parts]).astype(float)


class Letter:
    """A sample with a mark on every pitch period, and the steady stretch that can be held."""
    def __init__(self, name):
        x = self.x = load(name)
        t = int(round(T))
        win = np.convolve(x * x, np.ones(t) / t, 'same')
        # How well each period matches the next; the steady part matches well and is loud.
        score = []
        for i in range(0, len(x) - 2 * t, t // 4):
            a, b = x[i:i + t], x[i + t:i + 2 * t]
            r = (a @ b) / (np.sqrt((a @ a) * (b @ b)) + 1e-9)
            score.append(max(r, 0) * np.sqrt(win[i + t]))
        best = int(np.argmax(score)) * (t // 4)
        first = best + int(np.argmax(np.abs(x[best:best + t])))
        marks = [first]
        for step in (t, -t):
            m = first
            while t <= m + step < len(x) - t:
                guess, ref = m + step, x[m - t // 2:m + t // 2]
                lags = range(-t // 10, t // 10 + 1)
                fit = [ref @ x[guess + l - t // 2:guess + l + t // 2] if guess + l + t // 2 <= len(x) and guess + l >= t // 2
                       else -1e9 for l in lags]
                m = guess + lags[int(np.argmax(fit))]
                marks.append(m)
        self.marks = np.array(sorted(m for m in marks if t <= m < len(x) - t))
        s = np.array([score[min(len(score) - 1, max(0, (m - t) // (t // 4)))] for m in self.marks])
        k = int(np.argmax(s))
        lo = hi = k
        while lo > 0 and s[lo - 1] > .75 * s[k]: lo -= 1
        while hi < len(s) - 1 and s[hi + 1] > .75 * s[k]: hi += 1
        self.steady = self.marks[lo:hi + 1]
        self.rms = np.sqrt((x[self.steady[0] - t // 2:self.steady[-1] + t // 2] ** 2).mean())

    @functools.lru_cache(None)
    def grain(self, mark, rate):
        """Two periods around a mark, windowed and resampled so the timbre is the speaker's."""
        half = int(T / rate)
        n = np.arange(-half, half + 1)
        return np.interp(mark + n * rate, np.arange(len(self.x)), self.x) * (.5 + .5 * np.cos(np.pi * n / half))


_letters = {}
def letter(c):
    if c not in _letters: _letters[c] = Letter(c)
    return _letters[c]


def read_song(path):
    """The text format (songs/twinkle.txt) as syllables like score.py's, notes as MIDI numbers with the tonic at C3."""
    beat, at, out = .6, 0, []
    for line in open(path, encoding='utf-8'):
        line = line.split('#')[0].strip()
        if line.startswith('bpm'): beat = 60 / float(line.split()[1])
        elif line:
            row = line.split()
            for i, item in enumerate(row):
                sounds, semi, beats = item.split(':')
                onset, vowel, coda = sounds.split('-')
                start, last = .4 + at * beat, i == len(row) - 1
                out.append(dict(onset=onset, vowel=vowel, coda=coda, start=start, notes=[(start, 48 + int(semi))], last=last,
                                end=start + float(beats) * beat * (.86 if last else 1), gain=1, solo=False))
                at += float(beats)
    return out


def level(x, target=.2):
    """AnimaleseMixer.Level and Fade."""
    loud = x[np.abs(x) > 1e-4]
    x = np.tanh(x * target / np.sqrt((loud ** 2).mean()) * 1.1) / 1.1 * .9
    n = int(.004 * SR); ramp = np.arange(n) / n
    x[:n] *= ramp; x[-n:] *= ramp[::-1]
    return x


def pitch_curve(notes, size, rng, scoop):
    """Hz at every output sample: short slides between notes, a slow drift, and vibrato that grows on long notes."""
    t = np.arange(size) / SR
    semi, vibrato = np.full(size, float(notes[0][1])), np.zeros(size)
    for (_, was, _), (start, note, end) in zip([notes[0]] + notes, notes):
        a, b = int((start - .1) * SR), int((start + .1) * SR)
        semi[a:b] += (note - was) / (1 + np.exp(-(t[a:b] - start + .015) / .012)); semi[b:] += note - was
        a, b = int(start * SR), int(end * SR)
        into = t[a:b] - start
        vibrato[a:b] += (np.clip((into - .3) / .4, 0, 1) * .3 * np.sin(2 * np.pi * 5.3 * scoop * into)
                         * np.clip((end - start - into) / .1, 0, 1))
    knots = np.arange(0, t[-1] + 1, .5)
    return 440 * 2 ** ((semi - 69 + vibrato + np.interp(t, knots, rng.normal(0, .06, len(knots)))) / 12)


def sing(part, semitone, seed=1, late=0.0, loose=0.0, cents=0.0, transpose=0):
    """One sailor (speaking pitch `semitone`, above C0 as in VoiceProfile) singing a part; not levelled."""
    rng = np.random.default_rng(seed)
    rate = 2 ** ((semitone - 48) / 12)
    moved = []
    for s in part:
        d = late + rng.normal(0, loose)
        moved.append(dict(s, start=s['start'] + d, end=s['end'] + d, notes=[(a + d, p + transpose + cents / 100) for a, p in s['notes']]))
    part = moved
    size = int((part[-1]['end'] + .6) * SR)
    flat = [(a, p, b) for s in part for (a, p), (b, _) in zip(s['notes'], s['notes'][1:] + [(s['end'], 0)])]
    out, f0 = np.zeros(size), pitch_curve(flat, size, rng, rng.uniform(.92, 1.08))
    # One set of pitch pulses for the whole song, so neighbouring sounds stay in phase where they overlap.
    cycles = np.cumsum(f0) / SR
    pulses = np.searchsorted(cycles, np.arange(1, int(cycles[-1])))

    def voiced(c, start, length, gain, attack=.012, release=.02, speed=1):
        L = letter(MADE_FROM.get(c, (c,))[0])
        hold = c in VOWELS or c in SUSTAINED
        path = L.steady if hold else L.marks
        wander = rng.uniform(0, 2 * len(path))
        first, last = np.searchsorted(pulses, [(start - attack / 2) * SR, (start + length + release / 2) * SR])
        if last - first < 1: return
        pad = int(2 * T / rate) + 2
        base = pulses[first] - pad
        buf = np.zeros(pulses[last - 1] + pad - base)
        for p in pulses[first:last]:
            t = p / SR - start
            if hold:     # drift back and forth over the steady periods, blending neighbours: one repeated would buzz,
                         # and hopping between them sounds rough
                span = max(1, len(path) - 1)
                k = abs((wander + t * 12 + span) % (2 * span) - span)
                i = min(int(k), len(path) - 1)
                g = L.grain(path[i], rate) * (1 - k + i) + L.grain(path[min(i + 1, len(path) - 1)], rate) * (k - i)
            else:
                g = L.grain(path[np.argmin(np.abs(path - (path[0] + max(0, t) * SR * rate * speed)))], rate)
            a = p - len(g) // 2 - base
            # The more pulses a second, the louder the sum: keep it level as the pitch moves.
            buf[a:a + len(g)] += g * max(0, min(1, (t + attack / 2) / attack, (length + release / 2 - t) / release)) \
                                 * (200 / f0[p]) ** .5
        body = buf[pad:-pad] if len(buf) > 3 * pad else buf
        buf *= gain * .15 / (np.sqrt((body ** 2).mean()) + 1e-9)
        a, b = max(0, base), min(size, base + len(buf))
        out[a:b] += buf[a - base:b - base]

    def unvoiced(c, end, length, gain):
        name, speed = MADE_FROM.get(c, (c, 1))
        x = letter(name).x
        x = x[:int(UNVOICED[c] * speed * SR)]
        x = x * UNVOICED_PEAK[c] / np.abs(x).max()      # as recorded, k is six times louder than t
        y = np.interp(np.arange(0, len(x) - 1, speed * max(rate ** .5, .8)), np.arange(len(x)), x)
        y = y[-max(64, int(length * SR)):]              # hurried: the end is where the burst is
        n = min(len(y) // 3, int(.012 * SR))
        y[-n:] *= np.linspace(1, 0, n); y[:n // 2] *= np.linspace(0, 1, n // 2)
        a = int(end * SR) - len(y)
        if a >= 0: out[a:a + len(y)] += y * gain

    def duration(c): return UNVOICED[c] / max(rate ** .5, .8) if c in UNVOICED else VOICED_LENGTH[c]

    def consonants(text, end, squeeze, gain, release=.02, stretch=1):
        for c in reversed(text):
            d = duration(c) * squeeze * (1 if c in UNVOICED else stretch)
            if c in UNVOICED: unvoiced(c, end, d, gain)
            else: voiced(c, end - d, d, gain * (.5 if c == 'D' else .8), attack=min(.012, d / 3), release=min(release, d), speed=1 / squeeze)
            end -= d
        return end

    for i, s in enumerate(part):
        g, after = s['gain'] * (1.4 if s['solo'] else 1), part[i + 1] if i + 1 < len(part) else None
        # The vowel lands on the beat, so a syllable's opening consonants come out of the note before. On quick notes
        # they are hurried, leaving the vowel at least half the time.
        def squeeze(a, b):
            room = (b['start'] - a['start']) * .5
            need = sum(map(duration, a['coda'])) + sum(map(duration, b['onset']))
            return min(1, room / need) if need and b['start'] - a['end'] < .3 else 1
        consonants(s['onset'], s['start'], squeeze(part[i - 1], s) if i else 1, g)
        q = squeeze(s, after) if after else 1
        stop = s['end'] - (.04 if s['last'] else 0)
        if after: stop = min(stop, after['start'] - q * sum(map(duration, after['onset'])))
        stop = consonants(s['coda'], stop, q, g * .85, release=.05 if s['last'] else .02, stretch=1.5 if s['last'] else 1)
        v, length = s['vowel'], stop - s['start']
        fade = .06 if s['last'] and not s['coda'] else .02
        if after and not after['onset'] and not s['coda']: fade = .035
        if len(v) == 2:
            glide = min(.16, length * .4)
            voiced(v[0], s['start'], length - glide, g, release=min(.08, glide))
            voiced(v[1], s['start'] + length - glide, glide, g * .85, attack=min(.08, glide), release=fade)
        else: voiced(v, s['start'], length, g * (.75 if v == 'm' else 1), attack=.02, release=fade)
    return out


def stomp(rng):
    """A boot on a deck: a thud that falls in pitch, and a knock."""
    t = np.arange(int(.3 * SR)) / SR
    thud = np.sin(2 * np.pi * (rng.uniform(52, 62) * t + 2.2 * (1 - np.exp(-t * 30)))) * np.exp(-t * 18)
    knock = np.convolve(rng.normal(0, 1, len(t)), np.ones(40) / 40, 'same') * np.exp(-t * 60)
    return thud * .5 + knock * .9


def clap(rng):
    t = np.arange(int(.12 * SR)) / SR
    x = np.fft.rfft(rng.normal(0, 1, len(t))); f = np.fft.rfftfreq(len(t), 1 / SR)
    x *= np.exp(-(np.log(np.maximum(f, 1) / rng.uniform(1100, 1700)) / .55) ** 2)
    x = np.fft.irfft(x, len(t)); x /= np.abs(x).max()
    return x * (np.exp(-t * 70) + .5 * np.exp(-np.maximum(t - .009, 0) * 60) * (t > .009)) * .3


def beat(times, sound, people, rng):
    """Everyone stamping or clapping at once, spread across the deck and not quite together."""
    out = np.zeros((int((max(times) + 1) * SR), 2))
    for _ in range(people):
        pan, late = rng.uniform(-.8, .8), rng.normal(0, .008)
        for t in times:
            y = sound(rng) * rng.uniform(.75, 1) / people ** .5
            a = max(0, int((t + late + rng.normal(0, .006)) * SR))
            place(out, y, pan, a)
    return out


def place(mix, x, pan, at=0):
    n = min(len(x), len(mix) - at)
    mix[at:at + n, 0] += x[:n] * np.cos((pan + 1) * np.pi / 4); mix[at:at + n, 1] += x[:n] * np.sin((pan + 1) * np.pi / 4)


def measured(x):
    """Pitch by autocorrelation, for the check."""
    x = (x - x.mean()) * np.hanning(len(x)); n = len(x)
    a = np.fft.irfft(np.abs(np.fft.rfft(x, 2 * n)) ** 2)[:n]
    w = np.fft.irfft(np.abs(np.fft.rfft(np.hanning(n), 2 * n)) ** 2)[:n]
    a = a / a[0] / (w / w[0] + 1e-3)
    lo, hi = SR // 800, min(SR // 60, n * 2 // 3)
    peaks = [i for i in range(lo, hi) if a[i] >= a[i - 1] and a[i] >= a[i + 1]]
    top = max(a[i] for i in peaks)
    return SR / next(i for i in peaks if a[i] > .88 * top)


def check(name, x, part, transpose=0):
    """Pitch of every note long enough to measure, against the score."""
    cents = []
    for s in part:
        for (a, p), (b, _) in zip(s['notes'], s['notes'][1:] + [(s['end'], 0)]):
            if b - a < .3: continue
            i = int((a + .05) * SR)
            cents.append(1200 * np.log2(measured(x[i:i + int(min(.16, b - a - .15) * SR)]) / (440 * 2 ** ((p + transpose - 69) / 12))))
    c = np.abs(cents)
    print(f'  {name}: {len(c)} notes, median {np.median(c):.0f} cents off, {np.sum(c > 50)} more than a quarter tone')


def save(name, x):
    path = os.path.join(OUT, name + '.wav')
    with wave.open(path, 'wb') as w:
        w.setnchannels(1 if x.ndim == 1 else 2); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((np.clip(x, -1, 1) * 32767).astype('<i2').tobytes())
    print(f'  {path}  {len(x) / SR:.1f} s, peak {np.abs(x).max():.2f}')


# Two sailors a part: speaking pitch (semitones above C0), pan, lateness. Pitches are inside VoiceRoll's ranges.
CHOIR = dict(soprano=[(60, -.35, .0), (63, .5, .012)], alto=[(55, .3, .004), (57, -.6, -.006)],
             tenor=[(46, -.1, .0), (50, .7, .01)], bass=[(39, .15, .006), (42, -.75, .014)])


# Others for a second part of the same kind, so that it can be told from the first.
OTHERS = dict(soprano=[(62, -.7, .008), (58, .2, -.004)], alto=[(53, .8, .01), (58, -.8, .006)],
              tenor=[(44, .85, -.005), (48, -.45, .008)], bass=[(40, -.4, .004), (37, .5, .01)])
# Everyone on one tune, when a score has a single part: the verse is the first of them alone, and in
# the chorus the deeper half sing an octave below.
CREW = dict(men=[(46, -.1, .0), (50, .6, .01), (39, .2, .006), (42, -.7, .014), (44, .85, -.005), (48, -.45, .008)],
            women=[(55, .1, .004), (57, -.6, -.006), (60, -.35, .0), (63, .5, .012), (53, .8, .01), (58, -.8, .006)])
LEAD, UNDER, UNDER_HUM = 1.5, .35, .65      # how loud the lead and the others are while their words differ


def balance(song, name, size):
    """How loud a part is at every sample, so that the lead's words can be made out."""
    first = name == score.lead(song)
    g = np.ones(size)
    for other in song.parts if first else [name]:
        for a, b, hum in score.under(song, other):
            if first and hum: continue
            g[int(a * SR):int(b * SR)] = LEAD if first else UNDER_HUM if hum else UNDER
    n = int(.06 * SR)                # ease in and out: a running average, twice
    for _ in range(2):
        total = np.cumsum(np.pad(g, (n + 1, n), 'edge'))
        g = (total[2 * n + 1:] - total[:-2 * n - 1]) / (2 * n + 1)
    return g


def main():
    path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, 'songs', 'twinkle.txt')
    name = os.path.splitext(os.path.basename(path))[0]
    os.makedirs(OUT, exist_ok=True)
    if path.endswith('.txt'):
        part = read_song(path)
        for who, semi, up in (('man', 46, -2), ('woman', 55, 7)):
            x = sing(part, semi, transpose=up); check(who, x, part, up); save(f'{name}-{who}', level(x))
        return

    song = score.read(path)
    for x in song.notes: print(' ', x)
    print('  spelled out, not in the dictionary:', sorted(words.unknown) or 'none', '| more or fewer syllables than notes:', sorted(words.uneven) or 'none')
    length = max(s['end'] for p in song.parts.values() for s in p) + 1.5
    voices = np.zeros((int(length * SR), 2))
    lead, kinds = score.lead(song), []
    for n, (part_name, part) in enumerate(song.parts.items()):
        kind = score.kind(song, part_name)
        who = (OTHERS if kinds.count(kind) % 2 else CHOIR)[kind] if len(song.parts) > 1 else CREW['men' if kind in ('tenor', 'bass') else 'women']
        kinds.append(kind)
        low = sorted(range(1, len(who)), key=lambda i: who[i][0])[:len(who) // 2] if len(song.parts) == 1 else []
        for i, (semi, pan, late) in enumerate(who):
            # A solo is the first sailor of the part alone.
            x = sing([s for s in part if i == 0 or not s['solo']], semi, seed=10 * n + i, late=late, loose=.008, cents=(-4, 5, 7, -6, 3, -8)[i],
                     transpose=-12 if i in low else 0)
            if i in low[:1]: check(f'{part_name} (octave below)', x, [s for s in part if not s['solo']], -12)
            if i == 0:
                check(f'{part_name} ({kind})', x, part)
                if part_name == lead: save(name + '-lead-alone', level(x))
            place(voices, x * balance(song, part_name, len(x)), pan)
    voices *= .13 / np.sqrt((voices ** 2).mean())
    rng = np.random.default_rng(5)
    mix = voices.copy()
    for part_name, times in song.hits.items():
        foot = 'foot' in part_name.lower()
        b = beat(times, stomp if foot else clap, 5, rng)
        mix[:len(b)] += b[:len(mix)] * (.55 if foot else 1.2)
    save(name + '-crew', np.tanh(mix * 1.1) / 1.1)


if __name__ == '__main__':
    main()
