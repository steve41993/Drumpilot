// Minimal drum-staff renderer for the wireframes (not production code).
// drumSystem(opts) returns an SVG string for one system (one staff line with several measures).
//
// opts: { width, top, height, clef, ts: '4/4', final, markers, bpm, window,
//         cursor: { m, t }, measures: [ { n, beats, loop: 'start'|'mid'|'end'|'both', notes: [...] } ] }
// note: { t: beat position, i: instrument, d: 4|8|16, s: perfect|early|late|missed|wrong,
//         o: offset ms, a: ['acc','ghost','open','flam'], st: 'R'|'L', g: true (wrong-hit ghost mark) }
(function () {
  const SP = 10;
  const POS = { crash: -2, hh: -1, ride: 0, t1: 1, t2: 2, sn: 3, ft: 5, bd: 7, hhp: 9 };
  const XHEAD = { crash: 1, hh: 1, ride: 1, hhp: 1 };
  const FEET = { bd: 1, hhp: 1 };
  const COL = { perfect: '#00B84A', early: '#1E6BFF', late: '#FF8A00', missed: '#F0182D', wrong: '#5F6670' };

  function line(x1, y1, x2, y2, c, w) {
    return `<line x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}" stroke="${c}" stroke-width="${w}"/>`;
  }

  window.drumSystem = function (o) {
    const W = o.width, top = o.top ?? 70, ink = o.ink || '#111';
    const y = s => top + s * SP / 2;
    const H = o.height || y(8) + 62;
    const win = o.window || 60;
    const out = [];
    const lead = o.clef ? (o.ts ? 60 : 36) : 8;

    // Loop shading and cursor go first (behind the notes).
    const ms = o.measures, mw = (W - lead) / ms.length;
    ms.forEach((m, mi) => {
      if (!m.loop) return;
      const mx = lead + mi * mw;
      out.push(`<rect x="${mx}" y="${y(-9)}" width="${mw}" height="${y(13) - y(-9)}" fill="rgba(91,156,246,.09)"/>`);
      out.push(line(mx, y(-9), mx + mw, y(-9), '#5b9cf6', 3));
      if (m.loop === 'start' || m.loop === 'both')
        out.push(`<text x="${mx + 3}" y="${y(-9) + 13}" font-size="11" font-weight="700" fill="#1f5fc4">A</text>`);
      if (m.loop === 'end' || m.loop === 'both')
        out.push(`<text x="${mx + mw - 12}" y="${y(-9) + 13}" font-size="11" font-weight="700" fill="#1f5fc4">B</text>`);
    });

    for (let l = 0; l < 5; l++) out.push(line(0, y(l * 2), W, y(l * 2), ink, 1));
    out.push(line(0.5, y(0), 0.5, y(8), ink, 1));
    if (o.clef) {
      out.push(`<rect x="10" y="${y(2)}" width="4" height="${y(6) - y(2)}" fill="${ink}"/>`);
      out.push(`<rect x="17" y="${y(2)}" width="4" height="${y(6) - y(2)}" fill="${ink}"/>`);
    }
    if (o.ts) {
      const [a, b] = o.ts.split('/');
      out.push(`<text x="40" y="${y(4) - 1}" font-size="21" font-weight="700" font-family="Georgia,serif" text-anchor="middle" fill="${ink}">${a}</text>`);
      out.push(`<text x="40" y="${y(8) - 1}" font-size="21" font-weight="700" font-family="Georgia,serif" text-anchor="middle" fill="${ink}">${b}</text>`);
    }

    ms.forEach((m, mi) => {
      const mx = lead + mi * mw, B = m.beats || 4;
      const ix = mx + 26, iw = mw - 40;
      const X = t => ix + t / B * iw;
      const last = mi === ms.length - 1;
      if (o.final && last) {
        out.push(line(W - 7, y(0), W - 7, y(8), ink, 1));
        out.push(`<rect x="${W - 4}" y="${y(0)}" width="4" height="${y(8) - y(0)}" fill="${ink}"/>`);
      } else {
        out.push(line(mx + mw - 0.5, y(0), mx + mw - 0.5, y(8), ink, last ? 1.5 : 1.2));
      }
      if (m.n != null)
        out.push(`<text x="${mi === 0 ? 2 : mx + 5}" y="${y(-9) - 2}" font-size="12" fill="${ink}">${m.n}</text>`);

      if (o.cursor && o.cursor.m === mi) {
        const cx = X(o.cursor.t);
        out.push(`<rect x="${cx - 5}" y="${y(-4)}" width="10" height="${y(9) - y(-4)}" rx="5" fill="#5b9cf6" opacity=".92"/>`);
      }

      const hands = [], feet = [], ghosts = [];
      (m.notes || []).forEach(n => (n.g ? ghosts : FEET[n.i] ? feet : hands).push(n));
      drawVoice(hands, true);
      drawVoice(feet, false);
      ghosts.forEach(n => head(X(n.t), y(POS[n.i]), n.i, '#5F6670', .55, []));

      function chords(list) {
        const map = new Map();
        list.forEach(n => { const k = n.t.toFixed(4); if (!map.has(k)) map.set(k, []); map.get(k).push(n); });
        return [...map.values()].map(ns => ({ t: ns[0].t, d: Math.max(...ns.map(n => n.d || 4)), ns }))
          .sort((a, b) => a.t - b.t);
      }

      function drawVoice(list, up) {
        const cs = chords(list);
        cs.forEach(c => {
          c.x = X(c.t);
          const ys = c.ns.map(n => y(POS[n.i]));
          c.sx = up ? c.x + 5 : c.x - 5;
          c.base = up ? Math.max(...ys) : Math.min(...ys);
          c.tip = up ? Math.min(...ys) - 3.5 * SP : Math.max(...ys) + 3.5 * SP;
        });
        // Beam groups: consecutive 8ths/16ths inside the same beat.
        const groups = [];
        cs.forEach(c => {
          const g = groups[groups.length - 1];
          if (c.d >= 8 && g && g[0].d >= 8 && Math.floor(g[0].t + 1e-6) === Math.floor(c.t + 1e-6)) g.push(c);
          else groups.push([c]);
        });
        groups.forEach(g => {
          if (g.length > 1) {
            const by = up ? Math.min(...g.map(c => c.tip)) : Math.max(...g.map(c => c.tip));
            g.forEach(c => (c.tip = by));
            const a = g[0], b = g[g.length - 1];
            out.push(`<rect x="${a.sx - 0.6}" y="${up ? by : by - 4.5}" width="${b.sx - a.sx + 1.2}" height="4.5" fill="${ink}"/>`);
            for (let k = 0; k < g.length; k++) {
              if (g[k].d < 16) continue;
              const nxt = g[k + 1];
              const yy = up ? by + 7.5 : by - 12;
              if (nxt && nxt.d >= 16) out.push(`<rect x="${g[k].sx - 0.6}" y="${yy}" width="${nxt.sx - g[k].sx + 1.2}" height="4.5" fill="${ink}"/>`);
              else if (!(k > 0 && g[k - 1].d >= 16)) {
                const dir = k === g.length - 1 ? -8 : 8;
                out.push(`<rect x="${Math.min(g[k].sx, g[k].sx + dir)}" y="${yy}" width="8" height="4.5" fill="${ink}"/>`);
              }
            }
          } else if (g[0].d >= 8) {
            const c = g[0];
            for (let k = 0; k < (c.d >= 16 ? 2 : 1); k++) {
              const fy = c.tip + (up ? k * 7 : -k * 7);
              out.push(`<path d="M${c.sx} ${fy} q 9 ${up ? 8 : -8} 7 ${up ? 18 : -18}" stroke="${ink}" stroke-width="1.6" fill="none"/>`);
            }
          }
        });
        cs.forEach(c => {
          out.push(line(c.sx, c.base + (up ? -1 : 1), c.sx, c.tip, ink, 1.3));
          c.ns.forEach(n => head(c.x, y(POS[n.i]), n.i, n.s ? COL[n.s] : ink, 1, n.a || []));
          // Articulations above (hands) or below (feet).
          let ay = up ? Math.min(c.tip, y(-3)) - 9 : Math.max(c.tip, y(11)) + 11;
          const arts = new Set(c.ns.flatMap(n => n.a || []));
          if (arts.has('acc')) { out.push(`<path d="M${c.x - 5} ${ay - 4} L${c.x + 5} ${ay} L${c.x - 5} ${ay + 4}" stroke="${ink}" stroke-width="1.5" fill="none"/>`); ay += up ? -11 : 11; }
          if (arts.has('open')) out.push(`<circle cx="${c.x}" cy="${ay}" r="3.6" stroke="${ink}" stroke-width="1.3" fill="none"/>`);
          const st = c.ns.find(n => n.st);
          if (st) out.push(`<text x="${c.x}" y="${y(8) + 22}" font-size="12" font-weight="700" text-anchor="middle" fill="#444">${st.st}</text>`);
          if (o.markers) marker(c, up);
        });
      }

      function marker(c, up) {
        const judged = c.ns.filter(n => n.s && n.s !== 'missed' && n.o != null);
        if (!judged.length) return;
        const n = judged.reduce((a, b) => (Math.abs(b.o) > Math.abs(a.o) ? b : a));
        const ly = up ? y(-9) - 14 : y(17) + 4;
        const r = 15, dx = Math.max(-1, Math.min(1, n.o / win)) * r;
        out.push(line(c.x - r, ly, c.x + r, ly, '#cfd3da', 2));
        out.push(line(c.x, ly - 4, c.x, ly + 4, '#b5bac3', 1));
        out.push(`<circle cx="${c.x + dx}" cy="${ly}" r="3.6" fill="${COL[n.s]}"/>`);
        if (Math.abs(n.o) >= 25)
          out.push(`<text x="${c.x + dx + (n.o < 0 ? -6 : 6)}" y="${ly - 6}" font-size="9.5" font-weight="700" text-anchor="${n.o < 0 ? 'end' : 'start'}" fill="${COL[n.s]}">${n.o > 0 ? '+' : ''}${n.o}</text>`);
      }
    });

    function head(x, yy, inst, color, op, arts) {
      if (inst === 'crash' || POS[inst] <= -2) out.push(line(x - 9, y(-2), x + 9, y(-2), ink, 1));
      if (POS[inst] >= 10) out.push(line(x - 9, y(10), x + 9, y(10), ink, 1));
      const g = [];
      if (XHEAD[inst]) {
        g.push(line(x - 4.5, yy - 4.5, x + 4.5, yy + 4.5, color, 2));
        g.push(line(x - 4.5, yy + 4.5, x + 4.5, yy - 4.5, color, 2));
      } else {
        g.push(`<ellipse cx="${x}" cy="${yy}" rx="6" ry="4.3" transform="rotate(-20 ${x} ${yy})" fill="${color}"/>`);
      }
      if (arts.includes('ghost')) {
        g.push(`<text x="${x - 11}" y="${yy + 5}" font-size="15" fill="${color}">(</text>`);
        g.push(`<text x="${x + 7}" y="${yy + 5}" font-size="15" fill="${color}">)</text>`);
      }
      if (arts.includes('flam')) {
        const gx = x - 15;
        g.push(`<ellipse cx="${gx}" cy="${yy}" rx="3.8" ry="2.8" transform="rotate(-20 ${gx} ${yy})" fill="${color}"/>`);
        g.push(line(gx + 3.4, yy - 1, gx + 3.4, yy - 22, color, 1));
        g.push(line(gx - 2, yy - 9, gx + 8, yy - 17, color, 1));
      }
      out.push(`<g opacity="${op}">${g.join('')}</g>`);
    }

    return `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}">${out.join('')}</svg>`;
  };

  // Helpers to build common patterns.
  window.groove = function (opts = {}) {
    // 8th hi-hat, snare on 2 and 4, kick on 1 and 3 (+ optional extras).
    const n = [];
    for (let k = 0; k < 8; k++) n.push({ t: k / 2, i: 'hh', d: 8, a: opts.accents && k % 2 === 0 ? ['acc'] : [] });
    n.push({ t: 1, i: 'sn', d: 8 }, { t: 3, i: 'sn', d: 8 });
    n.push({ t: 0, i: 'bd', d: 4 }, { t: 2, i: 'bd', d: 4 }, { t: 2.5, i: 'bd', d: 8 });
    return n;
  };
  window.quarters = function (inst = 'hh') {
    return [0, 1, 2, 3].map(t => ({ t, i: inst, d: 4 }));
  };
  // Apply judgement states to notes: list of [index, state, offset].
  window.judge = function (notes, marks) {
    marks.forEach(([idx, s, o]) => { notes[idx].s = s; notes[idx].o = o; });
    return notes;
  };
})();
