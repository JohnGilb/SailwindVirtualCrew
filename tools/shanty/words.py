"""Words to letter samples, through the CMU Pronouncing Dictionary."""
import re
import cmudict

# Vowels become one or two letter samples (two glide); "y" held is the nearest thing to "ee" in the bank.
VOWELS = dict(AA='a', AE='a', AH='a', AO='o', AW='au', AY='ai', EH='e', ER='e', EY='ei', IH='i', IY='y',
              OW='ou', OY='oi', UH='u', UW='u')
# Capitals are made in sing.py from a lower-case sample: S = "sh" (an s slowed down), D = soft "th", Z = soft z.
CONSONANTS = dict(B='b', CH='tS', D='d', DH='D', F='f', G='g', HH='h', JH='j', K='k', L='l', M='m', N='n', NG='n', P='p',
                  R='r', S='s', SH='S', T='t', TH='f', V='v', W='w', Y='y', Z='Z', ZH='j')
# Not in the dictionary. "M" alone as a vowel is a hum.
EXTRA = {'wellerman': 'W EH1 L ER0 M AH0 N', 'aah': 'AA1', 'ooh': 'UW1', 'ohh': 'OW1', 'oo': 'UW1', "sev'n": 'S EH1 V N', 'briny': 'B R AY1 N IY0', 'mmh': 'MM', 'mm': 'MM', 'hmm': 'MM',
         'rhum': 'R AH1 M', 'tonguing': 'T AH1 NG IH0 NG', 'harpooned': 'HH AA0 R P UW1 N D',
         'wind': 'W IH1 N D',        # the dictionary lists "wind a rope" first
         'earleye': 'ER1 L AY1', 'santianna': 'S AE1 N T IY0 AE1 N AH0', 'belay': 'B IH0 L EY1', 'larboard': 'L AA1 R B ER0 D',
         'lubber': 'L AH1 B ER0', 'lubbers': 'L AH1 B ER0 Z', 'haul': 'HH AO1 L', "fo'c'sle": 'F OW1 K S AH0 L',
         'bosun': 'B OW1 S AH0 N', "bo'sun": 'B OW1 S AH0 N', "tops'l": 'T AA1 P S AH0 L', "stuns'l": 'S T AH1 N S AH0 L',
         "whaleman's": 'W EY1 L M AH0 N Z'}
CLUSTERS = {'pl', 'pr', 'bl', 'br', 'tr', 'dr', 'kl', 'kr', 'gl', 'gr', 'fl', 'fr', 'st', 'sp', 'sk', 'sl', 'sm', 'sn', 'sw',
            'tw', 'kw', 'tS', 'str', 'spr', 'skr', 'fy', 'my', 'Sr'}
_dict = cmudict.dict()
unknown, uneven = set(), set()


# Spelling to sounds, for words in no dictionary: the first that fits, left to right.
SPELLING = [(a, b.split()) for a, b in (x.split(':') for x in (
    'tch:CH|sch:S K|igh:AY|ch:CH|sh:SH|th:TH|ph:F|wh:W|ck:K|qu:K W|ng:NG|kn:N|wr:R|rh:R|ee:IY|ea:IY|oo:UW|ou:AW|ow:OW|oa:OW|'
    'ai:EY|ay:EY|oy:OY|oi:OY|au:AO|aw:AO|ie:IY|ei:EY|ey:IY|ew:UW|ue:UW|ar:AA R|er:ER|ir:ER|ur:ER|or:AO R|x:K S|a:AE|b:B|d:D|'
    'e:EH|f:F|g:G|h:HH|i:IH|j:JH|k:K|l:L|m:M|n:N|o:AA|p:P|q:K|r:R|s:S|t:T|u:AH|v:V|w:W|z:Z').split('|'))]
LONG = dict(a='EY', e='IY', i='AY', o='OW', u='UW')
# Scores written by hand sometimes join two words with a hyphen ("I-thought", "the-Old"). These start such a pair.
ALONE = set('i we you he she they the a an and for to of in on my so but oh'.split())


def plain(word):
    return re.sub(r"[^a-z']", '', re.sub('[\u2018\u2019\u00b4`]', "'", word.lower())).strip("'")


def lookup(w):
    return [EXTRA[w].split()] if w in EXTRA else _dict.get(w) or _dict.get(w.replace("'", ''))


def spell(w):
    """A guess from the spelling."""
    if lookup(w[:-1]) and w.endswith('s'): return lookup(w[:-1])[0] + ['Z']
    if w.endswith('in') and lookup(w + 'g'): return lookup(w + 'g')[0][:-1] + ['N']      # "hangin'"
    if w[0] == 'a' and len(w) > 4 and (lookup(w[1:]) or w.endswith('in') and lookup(w[1:] + 'g')): return ['AH0'] + (lookup(w[1:]) or [spell(w[1:])])[0]
    once = re.sub(r'([aiu])\1', r'\1', w)      # a vowel written out over two notes: "Kam-cha-at-ka-a"
    if once != w and lookup(once): return lookup(once)[0]
    for i in range(3, len(w) - 2):       # "longboat"
        if lookup(w[:i]) and lookup(w[i:]): return lookup(w[:i])[0] + lookup(w[i:])[0]
    w, out, i = re.sub(r"([^aeiou])\1", r'\1', w.replace("'", '')), [], 0
    while i < len(w):
        rest = w[i:]
        if rest[0] in LONG and re.fullmatch('[aeiou][^aeiouwxy]es?', rest): s, n = [LONG[rest[0]]], 1      # "bane"
        elif rest == 'e' and out: s, n = [], 1
        elif rest in ('a', 'i', 'o', 'e'): s, n = [dict(a='AH', i='IY', o='OW', e='IY')[rest]], 1
        elif rest[0] == 'y': s, n = ['Y' if i == 0 else 'IY' if len(rest) == 1 else 'IH'], 1
        elif rest[0] == 'c' and rest[:2] not in ('ch', 'ck'): s, n = ['S' if rest[1:2] in ('e', 'i', 'y') else 'K'], 1
        else: s, n = next((b, len(a)) for a, b in SPELLING if rest.startswith(a))
        out += s; i += n
    out = [x + '1' if x in VOWELS else x for x in out]
    return out if any(x[-1].isdigit() for x in out) else out + ['AH1']


def sounds(lines):
    """For each note's lyric (or None), the syllables to sing on it: [(onset, vowel, coda, (text, begins a word) or None)]."""
    out, word, unfinished = [[] for _ in lines], [], False      # word: [(note, text)]
    def finish():
        if not word: return
        whole = plain(''.join(t for _, t in word))
        pieces = [plain(t) for _, t in word]
        if len(word) > 1 and not lookup(whole) and pieces[0] in ALONE and lookup(''.join(pieces[1:])) and whole not in EXTRA:
            rest = word[1:]
            del word[1:]; finish()
            word.extend(rest); finish()
            return
        else:
            if not lookup(whole) and len(word) > 1 and all(map(lookup, pieces)):
                unknown.add(whole); said = [syllables(x, 1) for x in pieces]      # "earl-eye": as its pieces are said
            else:
                got = syllables(whole, len(word))
                said = [[s] for s in got[:len(word)]]; said[-1] += got[len(word):]
            for k, ((i, t), ss) in enumerate(zip(word, said)):
                out[i] += [(*s, (t, k == 0) if j == 0 else None) for j, s in enumerate(ss)]
        word.clear()
    for i, line in enumerate(lines):
        if line is None: continue
        parts = line.components if line.isComposite else [line]
        for c in parts:
            # One note can hold several words, written with a space, a slash, an underscore, a dot or a hyphen; a verse number isn't sung.
            texts = [x for x in re.split(r'[\s/_\u203f]+|(?<=\w)[.-](?=\w)', re.sub(r'^\s*\d+\s*[.)]\s*', '', c.text or '')) if plain(x)]
            for k, x in enumerate(texts):
                # What follows the start of a word belongs to it, even where the score forgot to say so; and the end of a
                # word that never started is a word, unless only the two together are one.
                if k or word and x[0].isupper() and word[-1][1][-1].islower() or not unfinished and (c.syllabic in ('single', 'begin', None) or lookup(plain(x)) or not word
                                            or not lookup(plain(word[-1][1] + x))): finish()
                word.append((i, re.sub('[\u00b4`]', '\u2019', x)))
                if k < len(texts) - 1: finish()
                unfinished = c.syllabic in ('begin', 'middle')
    finish()
    return out


def syllables(w, count):
    """A plain word's sounds as (onset, vowel, coda), at least one for each of the `count` notes it is written under."""
    said = lookup(w)
    if not said: unknown.add(w); said = [spell(w)]
    # Prefer the pronunciation with as many vowels as there are notes for it.
    said = min(said, key=lambda p: abs(sum(x[-1].isdigit() or x == 'MM' for x in p) - count))
    out, pending = [], ''
    for k, s in enumerate(said):
        base = s.rstrip('012')
        # "not", "caught": an o, as a British sailor has it; "far" and "aah" keep the a.
        if base == 'AA' and k + 1 < len(said) and said[k + 1] != 'R': base = 'AO'
        if s == 'MM': out.append(['', 'm', '']); pending = ''
        elif base in VOWELS:
            if out:          # consonants between two vowels: as many as can start a word go to the second
                cut = next(i for i in range(len(pending) + 1)
                           if len(pending) - i <= 1 or pending[i:] in CLUSTERS)
                out[-1][2] += pending[:cut]; pending = pending[cut:]
            out.append([pending, VOWELS[base], '']); pending = 'r' if base == 'ER' else ''
        else: pending += CONSONANTS[base]
    if out: out[-1][2] += pending
    if len(out) != count: uneven.add((w, count))
    while len(out) < count:  # more notes than vowels: carry the last vowel on, its ending at the very end
        o = out[-1]; out.append(['', o[1][-1], o[2]]); o[2] = ''
        if len(o[1]) == 2: o[1] = o[1][0]
    return [tuple(x) for x in out]
