const {test}=require('node:test'),assert=require('node:assert/strict'),{createHash}=require('node:crypto');
const path=require('node:path'),{pathToFileURL}=require('node:url'),{createRequire}=require('node:module');
const packagedWorker=process.env.JINDAN_TEST_PACKAGED_WORKER;
const runtimeRequire=packagedWorker?createRequire(path.join(path.resolve(packagedWorker),'package.json')):require;
const {createCanvas,loadImage}=runtimeRequire('@napi-rs/canvas');
const dxf=()=>new TextEncoder().encode(['0','SECTION','2','HEADER','9','$ACADVER','1','AC1015','0','ENDSEC','0','SECTION','2','ENTITIES','0','LINE','8','0','10','0','20','0','30','0','11','120','21','0','31','0','0','CIRCLE','8','0','10','60','20','40','30','0','40','20','0','TEXT','8','0','10','5','20','80','30','0','40','8','1','Synthetic CAD66 label','0','ENDSEC','0','EOF',''].join('\n'));
const modulePath=packagedWorker?pathToFileURL(path.join(packagedWorker,'node-cad.mjs')).href:'../../src/Jindan.Report.Worker/node-cad.mjs';
const renderPath=packagedWorker?pathToFileURL(path.join(packagedWorker,'engine/src/services/cadRender.js')).href:'../../src/Jindan.Report.Worker/engine/src/services/cadRender.js';
test('actual synthetic ASCII DXF line/circle/label produces bounded visible PNG with source hash and immutable bytes',async()=>{
 const {renderNodeCad}=await import(modulePath),{renderCadSvg}=await import(renderPath),bytes=dxf(),copy=bytes.slice();const vector=renderCadSvg('synthetic.dxf',bytes);assert.match(vector.svg,/Synthetic CAD66 label/);const out=await renderNodeCad('synthetic.dxf',bytes);assert.equal(out.mediaType,'image/png');assert.equal(out.previewOnly,true);assert.equal(out.sourceModified,false);assert.equal(out.sourceSha256,createHash('sha256').update(bytes).digest('hex'));assert.equal(out.sha256,createHash('sha256').update(out.bytes).digest('hex'));assert.ok(out.width>0&&out.width<=1600&&out.height>0&&out.height<=1600);assert.deepEqual(bytes,copy);const img=await loadImage(out.bytes),canvas=createCanvas(img.width,img.height);canvas.getContext('2d').drawImage(img,0,0);const rgba=canvas.getContext('2d').getImageData(0,0,img.width,img.height).data;assert.ok([...rgba].filter((v,i)=>i%4===0&&v>100).length>100,'Expected visible geometry/text pixels beyond background');
});
test('actual library-generated DWG2018 is decoded to preview, without claiming external DWG fidelity',async()=>{
 const fs=require('node:fs');
 const manifest=runtimeRequire.resolve.paths('nasjidwg').map(dir=>path.join(dir,'nasjidwg','package.json')).find(file=>fs.existsSync(file));
 assert.ok(manifest,'CAD dependency must be reachable from the selected worker');
 const entry=path.resolve(path.dirname(manifest),JSON.parse(fs.readFileSync(manifest,'utf8')).exports['.'].import);
 const {readDxf,writeDwg2018}=await import(pathToFileURL(entry).href),{renderNodeCad}=await import(modulePath);const drawing=readDxf(dxf()),result=writeDwg2018(drawing),bytes=result.data;assert.deepEqual(result.skipped,[]);assert.match(new TextDecoder().decode(bytes.subarray(0,6)),/^AC\d{4}$/);const out=await renderNodeCad('synthetic-library-roundtrip.dwg',bytes);assert.ok(out.bytes.length>100&&out.width<=1600);
});
test('malformed/unsupported/size/PNG limits reject explicitly',async()=>{
 const {renderNodeCad}=await import(modulePath);for(const [name,bytes]of [['bad.dxf',new TextEncoder().encode('not a drawing')],['bad.dwg',new TextEncoder().encode('AC1032badbadbad')]])await assert.rejects(renderNodeCad(name,bytes),e=>e.code==='INVALID_CAD');await assert.rejects(renderNodeCad('wrong.pdf',dxf()),e=>e.code==='UNSUPPORTED_FORMAT');for(const options of [{maxInputBytes:1},{maxSvgBytes:1},{maxPngBytes:1}])await assert.rejects(renderNodeCad('synthetic.dxf',dxf(),options),e=>['CAD_LIMIT','UNSAFE_SVG'].includes(e.code));
});
test('pre/during parse/raster cancellation returns no preview success',async()=>{
 const {renderNodeCad}=await import(modulePath);for(const stage of ['pre','cad-parse','cad-rasterize']){const c=new AbortController();if(stage==='pre')c.abort();await assert.rejects(renderNodeCad('synthetic.dxf',dxf(),{signal:c.signal,onProgress:p=>{if(p.stage===stage)c.abort();}}),e=>e.code==='CANCELLED');}
});
test('SVG boundary rejects scripts external references CSS foreignObjects declarations and nonfinite values',async()=>{
 const {sanitizeCadSvg}=await import(modulePath);const wrap=body=>`<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100">${body}</svg>`;for(const body of ['<script>alert(1)</script>','<foreignObject><div>x</div></foreignObject>','<image href="https://example.invalid/x"/>','<path d="M0 0" style="fill:url(file:///a)"/>','<g onload="alert(1)"/>','<path d="M0 0" fill="url(http://bad)"/>','<circle cx="NaN" cy="0" r="2"/>','<use href="#foo"/>'])assert.throws(()=>sanitizeCadSvg(wrap(body)),e=>e.code==='UNSAFE_SVG');assert.throws(()=>sanitizeCadSvg('<!DOCTYPE svg [<!ENTITY x SYSTEM "file:///x">]>'+wrap('<text>&x;</text>')),e=>e.code==='UNSAFE_SVG');assert.equal(sanitizeCadSvg(wrap('<path d="M0 0L10 10" stroke="#ffffff"/>')).width,100);
});
