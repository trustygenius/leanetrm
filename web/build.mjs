import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import {bundleApplication} from './bundle-app.mjs';
import {createHash} from 'node:crypto';
mkdirSync('dist', { recursive: true });
const moduleNames=existsSync('src/modules')?readdirSync('src/modules',{withFileTypes:true}).filter(d=>d.isDirectory()).map(d=>d.name).sort():[];
const moduleCss=moduleNames.map(name=>`src/modules/${name}/styles.css`).filter(existsSync).map(p=>readFileSync(p,'utf8')).join('\n');
const modulePages=moduleNames.map(name=>`src/modules/${name}/pages.html`).filter(existsSync).map(p=>readFileSync(p,'utf8')).join('');
for (const file of ['end-of-day.css','curve-mark.css','position.html','position-window.css']) copyFileSync(`src/${file}`, `dist/${file}`);
const baseCss=readFileSync('src/app.css','utf8');
if(baseCss.split('/* module-styles */').length!==2)throw Error('src/app.css must mark its module-styles splice point once.');
writeFileSync('dist/app.css',baseCss.replace('/* module-styles */',()=>moduleCss)+'\n'+readFileSync('src/appearance.css','utf8'));
// The pop-out Blotter (blotter.html) draws the main page's own Blotter markup: the regions index.html marks, each once, in its includes.
const regions=new Map();
const rawMain=readFileSync('src/index.html','utf8');
if(rawMain.split('<!-- module-pages -->').length!==2)throw Error('src/index.html must mark its module-pages splice point once.');
const main=rawMain.replace(/ *<!-- module-pages -->\n/,()=>modulePages).replace(/ *<!-- blotter-window: ([a-z]+) -->\n([\s\S]*?) *<!-- \/blotter-window: \1 -->\n/g,(_,name,body)=>{
 if(regions.has(name))throw Error(`The main page marks its ${name} Blotter region twice.`);regions.set(name,body);return body;});
let popout=readFileSync('src/blotter.html','utf8');
for(const [name,body] of regions){
 const include=`<!-- include: ${name} -->`;
 if(popout.split(include).length!==2)throw Error(`The Blotter window must include the ${name} region once.`);
 popout=popout.replace(include,()=>body);
}
if(/blotter-window:|<!-- include:|<!-- module-pages -->/.test(main+popout))throw Error('A Blotter window region or include is unmatched.');
writeFileSync('dist/index.html',main);writeFileSync('dist/blotter.html',popout);

mkdirSync('dist/vendor', {recursive:true});
for(const [source,target] of [
 ['node_modules/tabulator-tables/dist/js/tabulator_esm.min.js','tabulator.js'],
 ['node_modules/tabulator-tables/dist/css/tabulator.min.css','tabulator.css'],
 ['node_modules/tabulator-tables/LICENSE','TABULATOR-LICENSE'],
 ['node_modules/echarts/dist/echarts.esm.min.js','echarts.js'],
 ['node_modules/echarts/LICENSE','ECHARTS-LICENSE'],
 ['node_modules/echarts/NOTICE','ECHARTS-NOTICE'],
 ['node_modules/zrender/LICENSE','ZRENDER-LICENSE'],
 ['node_modules/klinecharts/LICENSE','KLINECHARTS-LICENSE'],
 ['node_modules/klinecharts/NOTICE','KLINECHARTS-NOTICE'],
 ['node_modules/klinecharts/licenses/LICENSE-lightweight-charts','KLINECHARTS-LICENSE-LIGHTWEIGHT-CHARTS'],
 ['node_modules/tslib/CopyrightNotice.txt','TSLIB-COPYRIGHT'],
 ['node_modules/tslib/LICENSE.txt','TSLIB-LICENSE'],
]) copyFileSync(source,'dist/vendor/'+target);

// The library's ES module reads process.env.NODE_ENV, which a browser does not define: state production, once, and nothing else.
const library=readFileSync('node_modules/klinecharts/dist/index.esm.js','utf8');
if(library.split('process.env.NODE_ENV').length!==2)throw Error('The chart library no longer reads process.env.NODE_ENV exactly once.');
writeFileSync('dist/vendor/klinecharts.js',library.replace('process.env.NODE_ENV',"'production'"));
const assetUrl=path=>path+'?v='+createHash('sha256').update(readFileSync('dist'+path)).digest('hex').slice(0,16);
for(const [name,page] of [['app.js','index.html'],['position-window.js','position.html'],['blotter-window.js','blotter.html']]){
 const metafile=await bundleApplication('dist',name);
 const imported=Object.values(metafile.outputs)[0].imports.map(item=>item.path);
 // Only the vendor modules this page imports are preloaded.
 const preloads=imported.map(file=>`<link rel="modulepreload" href="${file.slice(1)}">`).join('');
 const html=readFileSync('dist/'+page,'utf8'),entry=`<script type="module" src="/${name}"></script>`;
 if(html.split(entry).length!==2)throw Error('The built page must name one application module.');
 const versioned=html.replace(entry,preloads+`<script type="module" src="${assetUrl('/'+name)}"></script>`)
  .replace(/(<link rel="stylesheet" href=")(\/[^"]+)(">)/g,(_,before,path,after)=>before+assetUrl(path)+after);
 writeFileSync('dist/'+page,versioned);
}
