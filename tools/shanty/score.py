"""Reads a MusicXML (or MIDI) score into what sing.py needs, through music21.

A part is a list of sung syllables. One syllable can cover several notes (wordless notes carry its vowel on), and each
carries a loudness from the dynamics and hairpins, whether a "Solo" direction covers it, and its written text with
whether that begins a word (None when it has no words of its own).

The bars are played in the order a singer would: round each repeat once per verse of lyrics, or round the whole song when
verses are stacked under a score that has no repeats.

songs/<score's file name>.json can adjust a song, every entry optional:
    octaves   {who: octaves up or down}, who being a part's name, "verse" (what one sailor sings alone), "chorus" (the rest)
              or "all". A part's own entry counts before verse or chorus, and those before all.
    verse     "solo": the lead part is one sailor wherever no other part sings along. Scores that label their Verse and
              Chorus, or write Solo, don't need it.
"""
import bisect, collections, itertools, json, os, re, statistics, warnings
import music21 as m21
import words

warnings.simplefilter('ignore')

LOUD = dict(ppp=.3, pp=.4, p=.52, mp=.66, mf=.8, f=1.0, ff=1.18, fff=1.3)
GRACE = .08                      # seconds a grace note takes from the note before
FERMATA = 1.6                    # how much longer a held note lasts
HOLD = .6                        # how long into a note the lead still needs the others kept down
FIRST = .4                       # when the song starts
BPM = 100                        # for a score without a tempo
SETTINGS = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'songs')
HUMS = {'aah', 'ah', 'ahh', 'ooh', 'oo', 'oh', 'ohh', 'mmh', 'mm', 'mmm', 'hmm'}

Song = collections.namedtuple('Song', 'parts hits bars beat notes title')
"""parts: {name: syllables}; hits: {name: times}; bars: when each bar starts, and the last ends; beat: seconds in the first
quarter note; notes: what a person should know about how it was read; title: as the score gives it, or None."""


def read(path):
    s, said = m21.converter.parse(path), []
    if not s.parts[0].getElementsByClass('Measure'): s = s.makeNotation()
    bars = [list(p.getElementsByClass('Measure')) for p in s.parts]
    starts = [float(b.offset) for b in bars[0]]
    ends = starts[1:] + [max(starts[-1] + float(b[-1].duration.quarterLength) for b in bars if len(b) == len(starts))]
    lyrics = [_verses(p, b) for p, b in zip(s.parts, bars)]
    order = _order(s, bars[0], lyrics, said)
    seconds = _clock(s, said)

    at, when = [FIRST], []       # seconds each played bar starts
    for b, _, _ in order: at.append(at[-1] + seconds(starts[b], ends[b]))
    played, hits, seen = {}, {}, collections.Counter()
    for p, own, text in zip(s.parts, bars, lyrics):
        notes = []
        for (b, verse, last), t in zip(order, at):
            if b >= len(own): continue
            for n in _notes(own[b]):
                o = starts[b] + float(n.offset)
                notes.append((n, t + seconds(starts[b], o), seconds(o, o + float(n.quarterLength)), o,
                              _line(text.get(id(n)), verse)))
        if not notes: continue
        name = p.partName or 'Part'; seen[name] += 1
        if seen[name] > 1: name += f' {seen[name]}'
        if not any(n.pitches for n, *_ in notes): hits[name] = [t for _, t, *_ in notes]
        else: played[name] = (p, notes)
    parts = {name: _part(p, notes) for name, (p, notes) in played.items()}
    for name, syllables in _borrow(parts).items():
        if any(x['text'] or x['borrowed'] for x in syllables): parts[name] = syllables
        else: del parts[name]; said.append(f'{name} has no words and moves with no part that has: left out as an instrument')
    _adjust(parts, path)
    title = s.metadata and s.metadata.title
    return Song(parts, hits, at, seconds(0, 1), said, None if title == 'Title' else title)      # MuseScore's blank


def _adjust(parts, path):
    file = os.path.join(SETTINGS, os.path.splitext(os.path.basename(path))[0] + '.json')
    if not os.path.exists(file): return
    with open(file, encoding='utf-8') as f: how = json.load(f)
    if how.get('verse') == 'solo':
        first = _lead(parts)
        others = {round(x['start'], 2) for name, p in parts.items() if name != first for x in p}
        for x in parts[first]: x['solo'] = round(x['start'], 2) not in others
        runs = lambda: [(k, list(g)) for k, g in itertools.groupby(parts[first], key=lambda x: x['solo'])]
        for alone, run in runs()[1:-1]:
            if alone and len(run) < 4:           # a word off the others' beat doesn't break up a chorus
                for x in run: x['solo'] = False
        for alone, run in runs():
            if alone: continue
            # A shout landing on the end of the verse isn't the chorus, which starts after a breath.
            breath = next((i + 1 for i, x in enumerate(run) if x['last']), len(run))
            if breath < 4 and run[0] is not parts[first][0]:
                for x in run[:breath]: x['solo'] = True
    octaves = how.get('octaves', {})
    for name in octaves.keys() - {'all', 'verse', 'chorus'} - parts.keys():
        raise SystemExit(f'{file}: no part called "{name}"; there are {", ".join(parts)}')
    for name, part in parts.items():
        for x in part:
            up = octaves.get(name, octaves.get('verse' if x['solo'] else 'chorus', octaves.get('all', 0)))
            x['notes'] = [(t, pitch + 12 * up) for t, pitch in x['notes']]


def lead(song):
    """The part to follow on screen: the one with most words of its own."""
    return _lead(song.parts)


def _lead(parts):
    return max(parts, key=lambda n: sum(x['text'] is not None for x in parts[n]))


def under(song, name):
    """[(start, end, humming)]: when this part sings something other than the lead's words over them."""
    first = song.parts[lead(song)]
    if name == lead(song): return []
    # Once the lead is only holding a note there is nothing to hide, and an answer can come through.
    busy = [(x['start'], min(x['end'], x['start'] + HOLD)) for x in first]
    said = [(x['start'], _sound(x)) for x in first]
    clash = []
    for x in song.parts[name]:
        over = sum(max(0, min(b, x['end']) - max(a, x['start'])) for a, b in busy)
        with_lead = any(abs(t - x['start']) < .1 and s == _sound(x) for t, s in said)
        clash.append(None if over < .15 else not with_lead)      # None: the lead is silent
    # One or two syllables that happen to coincide don't make it the same line, nor does a moment's clash need hiding.
    part = song.parts[name]
    for wanted, small in ((True, lambda i, j: j - i < 3 and 0 < i and j < len(part)), (False, lambda i, j: part[j - 1]['end'] - part[i]['start'] < .5)):
        i = 0
        while i < len(part):
            j = i
            while j < len(part) and bool(clash[j]) == bool(clash[i]): j += 1
            if bool(clash[i]) != wanted and small(i, j): clash[i:j] = [wanted] * (j - i)
            i = j
    out, word = [], ''
    for x, c in zip(part, clash):
        if x['text']: word = words.plain(x['text'][0])
        if c: out.append((x['start'], x['end'], word in HUMS))
    return out


def _sound(x): return x['onset'], x['vowel'], x['coda']


def on_screen(song, name):
    """The lead part, with what others sing while it is silent or holding a note: an answering phrase, or the first words
    of one that the lead joins."""
    out = list(song.parts[name])
    for other, part in song.parts.items():
        if other == name: continue
        begins = [i for i, x in enumerate(part) if x['text'] and x['text'][1]]
        begins = [i for i in begins if i == 0 or part[i]['start'] - part[i - 1]['end'] > .05]     # after a rest
        for i in begins:
            here = [x['start'] for x in out if x['text']]
            j = i
            while j < len(part) and (j == i or part[j]['start'] - part[j - 1]['end'] < .05): j += 1
            phrase = part[i:j]
            joins = next((k for k, x in enumerate(phrase) if any(abs(x['start'] - h) < .05 for h in here)), len(phrase))
            phrase = phrase[:joins]
            if not phrase or joins < j - i and not (part[i + joins]['text'] or (0, False))[1]: continue
            if any(words.plain(x['text'][0]) in HUMS for x in phrase if x['text']): continue
            if any(phrase[0]['start'] - .05 < h < phrase[-1]['start'] + .05 for h in here): continue
            out += [x for x in phrase if not any(abs(x['start'] - y['start']) < .05 for y in out)]
            out.sort(key=lambda x: x['start'])
    # A word the lead was holding ends, on screen, when the next begins.
    return [dict(a, end=min(a['end'], b['start']), notes=[n for n in a['notes'] if n[0] < b['start']] or a['notes'][:1])
            for a, b in zip(out, out[1:])] + out[-1:]


def kind(name, part):
    """soprano, alto, tenor or bass: by the part's name, or else by how high it lies."""
    n = name.lower()
    for k in ('soprano', 'alto', 'tenor', 'bass'):
        if k in n: return k
    middle = statistics.median(p for x in part for _, p in x['notes'])
    if re.search(r'\b(women|woman|female|girls)\b', n): return 'soprano' if middle >= 66 else 'alto'
    if re.search(r'\b(men|man|male|boys)\b', n): return 'tenor' if middle >= 52 else 'bass'
    return 'soprano' if middle >= 66 else 'alto' if middle >= 60 else 'tenor' if middle >= 51 else 'bass'


def _notes(bar):
    return [n for n in bar.flatten().notes if not isinstance(n, m21.harmony.Harmony)]


def _verses(part, bars):
    """{id of note: (lyrics by verse, whether it is common to all verses, whether it leads into the next verse)}"""
    out, run = {}, []
    def finish():        # a stretch with only verse 1 under it is a chorus; a short one is verse 1 having more syllables
        for i in run: out[i][1] = len(run) >= 4
        run.clear()
    for b in bars:
        notes = [n for n in _notes(b) if n.lyrics]
        for n in notes:
            by = {l.number: l for l in n.lyrics}
            out[id(n)] = [by, False, False]
            if set(by) == {1}: run.append(id(n))
            elif 1 in by: finish()
        # Words for verse 2 and on, after verse 1 has ended, just before going back: the next verse's first words.
        if isinstance(b.rightBarline, m21.bar.Repeat):
            for n in reversed(notes):
                if 1 in out[id(n)][0]: break
                out[id(n)][2] = True
    finish()
    return out


def _line(found, verse):
    if not found: return None
    by, common, leads = found
    return by.get(1 if common else verse + 1 if leads else verse)


def _order(s, bars, lyrics, said):
    """[(bar, verse, whether it is the last time)] in playing order."""
    numbers = [set() for _ in bars]      # the verses written under each bar, in any part
    for part, own in zip(s.parts, lyrics):
        for i, b in enumerate(part.getElementsByClass('Measure')):
            for n in _notes(b):
                if id(n) in own and i < len(numbers): numbers[i] |= set(own[id(n)][0])
    ending = {}                          # bar: the passes its bracket is for
    for r in s.parts[0].recurse().getElementsByClass('RepeatBracket'):
        for b in r.getSpannedElements():
            if b in bars: ending[bars.index(b)] = set(r.numberRange)
    if any(True for _ in s.recurse().getElementsByClass('RepeatExpression')):
        said.append('has a D.C., D.S. or coda, which is ignored')

    def times(a, b): return max([max(n) for n in numbers[a:b + 1] if n] or [1])
    sections, start = [], 0
    for i, b in enumerate(bars):
        left, right = b.leftBarline, b.rightBarline
        if isinstance(left, m21.bar.Repeat) and left.direction == 'start': start = i
        if isinstance(right, m21.bar.Repeat) and right.direction == 'end':
            sections.append((start, i, max(2, right.times or 0, times(start, i)))); start = i + 1
    if not sections:
        n = times(0, len(bars) - 1)
        if n > 1: said.append(f'{n} verses and no repeats: the whole song is sung {n} times')
        return [(i, v, v == n) for v in range(1, n + 1) for i in range(len(bars))]

    out, i = [], 0
    for a, b, n in sections:
        out += [(k, 1, True) for k in range(i, a)]
        last = b                         # a section's last ending lies after its repeat
        while last + 1 in ending: last += 1
        endings = [ending[k] for k in range(a, last + 1) if k in ending]
        n = max([n] + [max(e) for e in endings])
        for v in range(1, n + 1):
            want = v
            # More verses than the brackets allow for: the one that goes back until the last time.
            if endings and n > max(map(max, endings)): want = max(map(max, endings)) if v == n else min(map(min, endings))
            out += [(k, v, v == n) for k in range(a, last + 1) if k not in ending or want in ending[k]]
        if n > 2: said.append(f'bars {a + 1}-{last + 1} are sung {n} times, once a verse')
        i = last + 1
    return out + [(k, 1, True) for k in range(i, len(bars))]


def _clock(s, said):
    """A function giving the seconds between two places in the score, through its tempo changes and held notes."""
    tempo = {}
    for p in s.parts:
        for t in p.flatten().getElementsByClass('MetronomeMark'):
            if t.getQuarterBPM(): tempo.setdefault(float(t.offset), 60 / t.getQuarterBPM())
    if not tempo: said.append(f'has no tempo: {BPM} beats a minute')
    tempo.setdefault(0.0, tempo[min(tempo)] if tempo else 60 / BPM)
    held = set()
    for p in s.parts:
        for n in p.flatten().notes:
            if any(isinstance(e, m21.expressions.Fermata) for e in n.expressions):
                held.add((float(n.offset), float(n.offset) + float(n.quarterLength)))
    marks = sorted(tempo)
    cuts = sorted(set(marks) | {x for h in held for x in h})
    def seconds(a, b):
        total, edges = 0, [a] + [c for c in cuts if a < c < b] + [b]
        for x, y in zip(edges, edges[1:]):
            middle = (x + y) / 2
            rate = tempo[marks[max(0, bisect.bisect_right(marks, middle) - 1)]]
            total += (y - x) * rate * (FERMATA if any(h[0] <= middle < h[1] for h in held) else 1)
        return total
    return seconds


def _part(p, notes):
    loud = _loudness(p)
    marks = [(float(t.offset), t.content.strip().lower()) for t in p.flatten().getElementsByClass('TextExpression')]
    labels = {'solo', 'choir', 'tutti', 'all'}
    if {'verse', 'chorus'} <= {t for _, t in marks}: labels |= {'verse', 'chorus'}      # a shanty's verse is one sailor's
    marks = [(o, t) for o, t in marks if t in labels]
    sounds = words.sounds([line for *_, line in notes])

    out = []
    for (n, start, length, o, _), sung in zip(notes, sounds):
        pitch = max(x.midi for x in n.pitches)
        if n.quarterLength == 0: start, length = start - GRACE, GRACE
        before = out[-1] if out else None
        joined = before is not None and start - before['end'] < .02
        if joined: before['end'] = min(before['end'], start)
        tied = n.tie is not None and n.tie.type in ('stop', 'continue')
        if not sung and joined and (tied or before['notes'][-1][1] != pitch):
            if not tied: before['notes'].append((start, pitch))
            before['end'] = start + length
            continue
        solo = next((t in ('solo', 'verse') for at, t in reversed(marks) if at <= o), False)
        common = dict(gain=loud(o), solo=solo, borrowed=False)
        if not sung:     # a wordless note after a rest, or repeating the note before it, sings the last vowel again
            coda = ''
            if joined: coda, before['coda'] = before['coda'], ''
            out.append(dict(common, onset='', vowel=before['vowel'][-1] if before else 'a', coda=coda, start=start,
                            end=start + length, notes=[(start, pitch)], text=None))
        for k, (onset, vowel, coda, text) in enumerate(sung or ()):      # several syllables on one note share it out
            a, b = (start + length * x / len(sung) for x in (k, k + 1))
            out.append(dict(common, onset=onset, vowel=vowel, coda=coda, start=a, end=b, notes=[(a, pitch)], text=text))
    return _lasts(out)


def _lasts(out):
    for a, b in zip(out, out[1:] + [None]):
        a['last'] = b is None or b['start'] - a['end'] > .05
    return out


def _borrow(parts):
    """Scores often write words under one part only, for everyone. A wordless stretch takes the words of the part it moves
    with, unless it carries on from an "aah" or is short enough to be one syllable over a few notes."""
    starts = {name: {round(x['start'], 2): x for x in p if x['text']} for name, p in parts.items()}
    done = {}
    for name, part in parts.items():
        out, last = [], ''
        for group in _stretches(part):
            first = group[0]
            notes = [(a, p, b, x) for x in group for (a, p), b in zip(x['notes'], [t for t, _ in x['notes'][1:]] + [x['end']])]
            if first['text']:
                last = words.plain(first['text'][0])
                notes = notes[1:]
            match = lambda other: sum(round(a, 2) in starts[other] for a, *_ in notes)
            best = max((o for o in parts if o != name), key=match, default=None)
            if not notes or best is None or last in HUMS or match(best) * 2 < len(notes) or first['text'] and len(notes) <= 3:
                out += group
                continue
            if first['text']:
                out.append(dict(first, notes=first['notes'][:1], end=notes[0][0]))
            for a, p, b, x in notes:
                theirs = starts[best].get(round(a, 2))
                if theirs: out.append(dict(x, **{k: theirs[k] for k in ('onset', 'vowel', 'coda')}, start=a, end=b, notes=[(a, p)],
                                           text=None, borrowed=True))
                elif out and a - out[-1]['end'] < .02: out[-1]['notes'].append((a, p)); out[-1]['end'] = b
                else: out.append(dict(x, start=a, end=b, notes=[(a, p)], text=None))
        done[name] = _lasts(out)
    return done


def _stretches(part):
    """Each written syllable with the wordless ones joined on to it; wordless ones after a rest on their own."""
    out = []
    for x in part:
        if out and not x['text'] and x['start'] - out[-1][-1]['end'] < .02: out[-1].append(x)
        else: out.append([x])
    return out


def _loudness(p):
    flat = p.flatten()
    steps = [(float(d.offset), LOUD.get(d.value, .8)) for d in flat.getElementsByClass('Dynamic')]
    wedges = []
    for w in p.recurse().getElementsByClass('DynamicWedge'):
        try: ends = [float(e.getOffsetInHierarchy(p)) for e in w.getSpannedElements()]
        except m21.sites.SitesException: continue
        if len(ends) > 1 and ends[-1] > ends[0]: wedges.append((ends[0], ends[-1], type(w).__name__ == 'Crescendo'))
    def at(o):
        g = next((v for s, v in reversed(steps) if s <= o), LOUD['mf'])
        for a, b, up in wedges:
            if a <= o <= b:      # towards the marking it leads to, or one step if there is none
                to = next((v for s, v in steps if b <= s <= b + 1 and v != g), g * (1.2 if up else .8))
                g += (to - g) * (o - a) / (b - a)
        return g
    return at
