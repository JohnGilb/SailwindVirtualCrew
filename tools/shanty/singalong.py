"""Builds the sing-along mockup: one self-contained page with the rendered songs, a picker, backdrops and the timed words.

    .venv/Scripts/python singalong.py out/wellerman.mxl [out/another.mxl ...]

Needs out/<name>-crew.wav from sing.py for each. Writes out/singalong.html from singalong.html.
"""
import base64, bisect, concurrent.futures, io, json, os, statistics, sys
import av
import score

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, 'out')
LINE = 32                        # letters a line should have, about
# A line shouldn't end on one of these: they belong with the word after.
JOINING = set("i he she we they we'll i'll he'd the and or but of to in on at for from with by my our your his her their its when that as is was were".split())

# Capitals on these start a line of the song; on others they may only be a name.
OPENING = JOINING | set("oh so well then now away haul heave way hey if no not all once one who soon before me there here".split())


def words_of(part):
    """[{syl: [{t, text, hops}], end, solo}]: hops are the times of further notes sung on a syllable."""
    words = []
    for s in part:
        later = [round(a, 3) for a, _ in s['notes']]
        if s['text'] is None:
            if words: words[-1]['syl'][-1]['hops'] += later; words[-1]['end'] = round(s['end'], 3)
            continue
        text, begins = s['text']
        if begins or not words: words.append(dict(syl=[], solo=s['solo']))
        words[-1]['syl'].append(dict(t=later[0], text=text, hops=later[1:]))
        words[-1]['end'] = round(s['end'], 3)
    return words


def lines_of(words, bars):
    """Splits the words into lines of about a bar (or two or four quick ones), preferring to break at rests, punctuation,
    capitals and long notes."""
    start = [w['syl'][0]['t'] for w in words]
    text = [''.join(s['text'] for s in w['syl']).strip('"\'\u2018\u2019\u201c\u201d') or '-' for w in words]
    bar = statistics.median(b - a for a, b in zip(bars, bars[1:]))
    letters = sum(len(t) + 1 for t in text) / sum(min(b, w['end'] + .3) - a for a, b, w in zip(start, start[1:] + [1e9], words))
    target = min((bar * n for n in (1, 2, 4)), key=lambda x: abs(x * letters - LINE))      # letters: a second
    beat = target / 4            # a quarter of a line, whatever the score calls it

    def here(i):                 # how bad it is to start a line at word i
        rest, held = start[i] - words[i - 1]['end'], start[i] - start[i - 1]
        k = bisect.bisect_left(bars, start[i] - .01)
        pickup = (bars[k] - start[i]) / beat if k < len(bars) else 0     # to the next bar line; a phrase starts on it or just before
        since = (start[i] - bars[k - 1]) / beat if k else 0
        loose = text[i - 1].lower() in JOINING
        return 3 + 1.2 * max(0, min(pickup, since) - (1 if pickup < since else 0)) + 2 * loose - min(rest / beat, 1) * 2 - min(held / beat, 2) * .9 - 1.5 * (text[i - 1][-1] in ',.;:!?') \
            - (2.4 if text[i].lower() in OPENING else .8) * (text[i][0].isupper() and text[i] != 'I') - 4 * (words[i]['solo'] != words[i - 1]['solo'])

    best = [(0, 0)] + [(1e9, 0)] * len(words)
    for j in range(1, len(words) + 1):
        for i in range(max(0, j - 16), j):
            # A long last note hangs over the end without making the line any longer.
            beats = min(words[j - 1]['end'] - start[i], start[j - 1] - start[i] + beat) / beat
            chars = sum(map(len, text[i:j])) + j - i - 1
            cost = best[i][0] + ((beats - 4) / 2) ** 2 + max(0, chars - 48) ** 2 * .03 + (here(i) if i else 0)
            if cost < best[j][0]: best[j] = (cost, i)
    cuts, j = [], len(words)
    while j: cuts.append((best[j][1], j)); j = best[j][1]
    return [words[i:j] for i, j in reversed(cuts)]


def uri(data, kind):
    return f'data:{kind};base64,' + base64.b64encode(data).decode()


def mp3(path):
    out = io.BytesIO()
    with av.open(path) as src, av.open(out, 'w', format='mp3') as dst:
        stream = dst.add_stream('libmp3lame', rate=44100); stream.bit_rate = 96000
        for frame in src.decode(audio=0):
            for p in stream.encode(frame): dst.mux(p)
        for p in stream.encode(None): dst.mux(p)
    return out.getvalue()


def prepare(path):
    """A song for the page, and a line about it."""
    name = os.path.splitext(os.path.basename(path))[0]
    song = score.read(path)
    lines = lines_of(words_of(score.on_screen(song, score.lead(song))), song.bars)
    title = song.title or name.replace('-', ' ').title()
    n = [sum(len(s['text']) for w in l for s in w['syl']) + len(l) - 1 for l in lines]
    took = [l[-1]['end'] - l[0]['syl'][0]['t'] for l in lines]
    return (dict(title=title, beat=song.beat, lines=lines, audio=uri(mp3(os.path.join(OUT, name + '-crew.wav')), 'audio/mpeg')),
            f'{title}: {len(lines)} lines, {min(n)}-{max(n)} characters, {min(took):.1f}-{max(took):.1f} s')


def main():
    with concurrent.futures.ProcessPoolExecutor(5) as pool: done = list(pool.map(prepare, sys.argv[1:]))
    for _, line in done: print(line)
    songs = [x for x, _ in done]
    with open(os.path.join(HERE, 'singalong.html'), encoding='utf-8') as f: page = f.read()
    for key, value in {
        '/*SONGS*/null': json.dumps(songs).replace('<', '\\u003c'),
        **{'{{%s}}' % b: uri(open(os.path.join(OUT, f'bg-{b}.jpg'), 'rb').read(), 'image/jpeg') for b in ('deck', 'dusk', 'sea')},
    }.items():
        assert key in page, key
        page = page.replace(key, value)
    target = os.path.join(OUT, 'singalong.html')
    with open(target, 'w', encoding='utf-8', newline='\n') as f: f.write(page)
    print(f'{target}: {len(page) / 1e6:.0f} MB')


if __name__ == '__main__':
    main()
