import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

const root = resolve(process.argv[2]);
const destination = process.env.ORCA_CHAT_SCRATCH_DIR;
if (!destination) throw new Error('ORCA_CHAT_SCRATCH_DIR is required.');
const report = JSON.parse(await readFile(join(root,'summary.json')));
const lines = (await readFile(join(root,'samples.csv'),'utf8')).trim().split('\n').slice(1);
const groups = {};
for (const line of lines) {
  const [,variant,characters,operation,,milliseconds] = line.split(',');
  const key = [characters,operation,variant].join('/');
  (groups[key] ??= []).push(+Number(milliseconds).toFixed(3));
}
const filename = 'azunote-latency-' + Date.now() + '.html';
const html = `<!doctype html><html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Azunote / Monaco 操作遅延の比較</title><style>
*{box-sizing:border-box}body{margin:0;padding:24px;font:14px/1.6 var(--font-sans,system-ui);background:var(--background,#fff);color:var(--foreground,#171717)}
h1{font-size:22px;margin:0 0 5px}p{margin:0 0 16px}.muted{color:var(--muted-foreground,#64748b)}
.controls{display:flex;gap:16px;flex-wrap:wrap;margin:20px 0}label{display:flex;gap:8px;align-items:center}
select{font:inherit;padding:6px 10px;border-radius:7px;border:1px solid var(--border,#ddd);background:var(--card,#fff);color:var(--foreground,#171717)}
.cards{display:grid;grid-template-columns:1fr 1fr;gap:16px}.card{padding:14px 18px;background:var(--card,#fff);border:1px solid var(--border,#ddd);border-radius:10px}
.numbers{font-size:25px;font-weight:650;font-variant-numeric:tabular-nums}.small{font-size:12px}
.master{color:var(--chart-1,#2563eb)}.monaco{color:var(--chart-2,#d97706)}
svg{display:block;width:100%;height:auto;margin:12px 0 0;overflow:visible}svg text{fill:var(--foreground,#171717);font:13px var(--font-sans,system-ui)}
.grid{stroke:var(--border,#ddd);stroke-width:1}.curve1{fill:var(--chart-1,#2563eb);stroke:var(--chart-1,#2563eb)}.curve2{fill:var(--chart-2,#d97706);stroke:var(--chart-2,#d97706)}
table{border-collapse:collapse;width:100%;margin:18px 0;font-variant-numeric:tabular-nums}th,td{text-align:right;padding:10px;border-bottom:1px solid var(--border,#ddd)}th:first-child,td:first-child{text-align:left}
tbody tr{cursor:pointer}tbody tr:hover,tbody tr.active{background:var(--accent,#eff6ff);color:var(--accent-foreground,#171717)}
.note{border-left:3px solid var(--chart-2,#d97706);padding:9px 14px;background:var(--muted,#f5f5f5);border-radius:3px;margin:18px 0}
@media(max-width:600px){body{padding:16px}.cards{gap:8px}.card{padding:10px}.numbers{font-size:20px}th,td{padding:7px 4px;font-size:12px}}
</style><body>
<h1>Azunote と Monaco の操作遅延</h1>
<p class="muted">master 938fc20 / Monaco aa93f54 · Release x64 · 59 Hz · 2026-11-20</p>
<div class="controls"><label>文書 <select id="size"><option value="10058">約1万文字</option><option value="1000082">約100万文字</option></select></label>
<label>操作 <select id="operation"></select></label></div>
<div class="cards"><div class="card"><strong class="master">master / 独自コンポーネント</strong><div class="numbers" id="master-numbers"></div><div class="small muted" id="master-detail"></div></div>
<div class="card"><strong class="monaco">Monaco 試作版</strong><div class="numbers" id="monaco-numbers"></div><div class="small muted" id="monaco-detail"></div></div></div>
<svg id="plot" viewBox="0 0 1000 270" role="img" aria-label="操作遅延の標本分布"></svg>
<p class="small muted">横軸: キー送信から画面で検出されるまで (ms)。点=各標本、太線=中央値、破線=p95。同じ横軸で比較。</p>
<div class="note" id="finding"></div>
<table><thead><tr><th>操作（行を選ぶと分布表示）</th><th>master 中央値 / p95</th><th>Monaco 中央値 / p95</th></tr></thead><tbody id="rows"></tbody></table>
<p class="small muted">各群: 単発・削除・補完は80回、連続入力は6バースト×32文字。連続入力の標本は独立ではありません。最終計測の全文字を照合し、欠落・重複なし。</p>
<p class="small muted">同じプレーンテキスト・Consolas 14。ASCIIキーと文書内単語補完を計測。画面取得の中央値は約16msで、約1フレームの観測誤差を含みます。IME・LSP・物理ディスプレイの応答は未計測。この試作のホスト同期と未接続機能を含む比較です。</p>
<script>
const samples=${JSON.stringify(groups)};const summary=${JSON.stringify(report.summary)};
const labels={'single-key':'単発入力','backspace':'Backspace','continuous-20keys-s':'連続入力 20キー/秒','continuous-100keys-s':'連続入力 100キー/秒','completion-warm':'補完表示 Ctrl+Space'};
const size=document.getElementById('size'),operation=document.getElementById('operation');
for(const [key,label] of Object.entries(labels)){const option=document.createElement('option');option.value=key;option.textContent=label;operation.append(option);}
const fmt=n=>n.toLocaleString('ja-JP',{minimumFractionDigits:1,maximumFractionDigits:1});
const find=(variant,op=operation.value)=>summary.find(s=>s.characters===+size.value&&s.operation===op&&s.variant===variant);
const ns='http://www.w3.org/2000/svg';
function element(name,attributes,text){const node=document.createElementNS(ns,name);for(const [k,v]of Object.entries(attributes))node.setAttribute(k,v);if(text!==undefined)node.textContent=text;return node;}
function render(){
 const plot=document.getElementById('plot');plot.replaceChildren();
 const all=['master','monaco'].flatMap(v=>samples[size.value+'/'+operation.value+'/'+v]);
 const largest=Math.max(...all),tick=largest>1000?500:largest>200?100:largest>80?25:10,max=Math.ceil(largest/tick)*tick;
 const x=n=>125+n/max*840;
 for(let n=0;n<=max;n+=tick){plot.append(element('line',{x1:x(n),x2:x(n),y1:20,y2:220,class:'grid'}));plot.append(element('text',{x:x(n),y:248,'text-anchor':'middle'},String(n)));}
 ['master','monaco'].forEach((variant,index)=>{
  const stat=find(variant),values=samples[size.value+'/'+operation.value+'/'+variant],y=75+index*95,cls=index?'curve2':'curve1';
  document.getElementById(variant+'-numbers').textContent=fmt(stat.p50)+' ms';
  document.getElementById(variant+'-detail').textContent='中央値 · p95 '+fmt(stat.p95)+' ms · n='+stat.n;
  plot.append(element('text',{x:110,y:y+4,'text-anchor':'end'},variant));
  values.forEach((value,i)=>{const point=element('circle',{cx:x(value),cy:y+(i*13%37)-18,r:2.7,class:cls,opacity:.42});point.append(element('title',{},fmt(value)+' ms'));plot.append(point);});
  plot.append(element('line',{x1:x(stat.p50),x2:x(stat.p50),y1:y-30,y2:y+30,class:cls,'stroke-width':4}));
  plot.append(element('line',{x1:x(stat.p95),x2:x(stat.p95),y1:y-30,y2:y+30,class:cls,'stroke-width':2,'stroke-dasharray':'5 4'}));
 });
 const tbody=document.getElementById('rows');tbody.replaceChildren();
 for(const [key,label]of Object.entries(labels)){const row=document.createElement('tr');row.tabIndex=0;if(key===operation.value)row.className='active';
  for(const value of [label,...['master','monaco'].map(v=>{const s=find(v,key);return fmt(s.p50)+' / '+fmt(s.p95)+' ms';})]){const cell=document.createElement('td');cell.textContent=value;row.append(cell);}
  row.onclick=()=>{operation.value=key;render();};row.onkeydown=e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();row.click();}};tbody.append(row);
 }
 document.getElementById('finding').textContent=+size.value<100000?'小文書では、単発入力・連続入力・補完表示でMonacoの観測遅延が小さくなりました。':'100万文字では、単発入力と補完はMonacoが速い一方、削除と連続入力はmasterの方が速くなりました。原因の切り分けは別途必要です。';
}
size.onchange=render;operation.onchange=render;render();
</script></body></html>`;
await writeFile(join(destination,filename),html);
console.log(join(destination,filename));
