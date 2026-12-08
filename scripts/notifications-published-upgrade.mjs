// Explicit storage-upgrade fixture, not an installed-host or normal visual gate.
import { createHash, randomUUID } from 'node:crypto';
import { spawn, spawnSync } from 'node:child_process';
import { createReadStream } from 'node:fs';
import { lstat, mkdir, mkdtemp, open, readFile, readdir, writeFile } from 'node:fs/promises';
import { dirname, join, parse, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

export const modes = ['pending','failed','delivering','sent','dead-transient','dead-denied','manual-retry','legacy-staged','legacy-cutover','legacy-retired'];
const repo = fileURLToPath(new URL('../', import.meta.url));
export async function noLinks(path) {
    let current = resolve(path);
    for (;;) {
        const info = await lstat(current);
        if (info.isSymbolicLink()) throw Error('Fixture paths must not contain links');
        if (current === parse(current).root) return;
        current = dirname(current);
    }
}
export async function createFixture(parent) {
    await noLinks(parent);
    const root = await mkdtemp(join(parent, 'notifications-published-upgrade-'));
    const token = randomUUID();
    await writeFile(join(root, 'owner.json'), JSON.stringify({version:1,token}), {flag:'wx'});
    return {root,token};
}
export async function assertOwner(root, token) {
    await noLinks(root);
    const path = join(root, 'owner.json'); await noLinks(path);
    if ((await lstat(path)).size > 1024) throw Error('Invalid fixture owner');
    const owner = JSON.parse(await readFile(path, 'utf8'));
    if (owner.version !== 1 || owner.token !== token || !/^[a-f0-9-]{36}$/.test(token)) throw Error('Invalid fixture owner');
}
export function child(program, args, {cwd=repo, timeout=30000, maxOutput=1048576}={}) {
    return new Promise((resolveResult, reject) => {
        const process = spawn(program, args, {cwd, shell:false, windowsHide:true, stdio:['ignore','pipe','pipe']});
        let bytes=0, stopped='', finished=false, output='';
        const stop = reason => {
            if(stopped)return;stopped=reason;
            if(globalThis.process.platform==='win32'&&process.pid)
                spawnSync('taskkill',['/PID',String(process.pid),'/T','/F'],{timeout:5000,maxBuffer:65536,windowsHide:true});
            process.kill('SIGKILL');
        };
        const timer = setTimeout(()=>stop('timeout'), timeout);
        const collect = chunk => { bytes+=chunk.length; if(bytes>maxOutput)stop('output limit');else output=(output+chunk.toString()).slice(-2048); };
        process.stdout.on('data',collect); process.stderr.on('data',collect);
        process.once('error', error=>{clearTimeout(timer);finished=true;reject(error);});
        process.once('close', (code,signal)=>{
            clearTimeout(timer);if(finished)return;
            resolveResult({code,signal,stopped,bytes,output});
        });
    });
}
// Persist at most a bounded archive under a fresh name; never overwrite/resume.
export async function saveArchive(source, destination, expected, {maxBytes=67108864, timeout=60000, fetchImpl=fetch}={}) {
    const deadline = new AbortController(); const timer=setTimeout(()=>deadline.abort(),timeout);
    let output, input, response;
    try {
        output=await open(destination,'wx');
        if (source instanceof URL) {
            let url=source;
            for(let hop=0;;hop++){
                if(url.protocol!=='https:'||url.username||url.password||url.port||!['github.com','release-assets.githubusercontent.com','objects.githubusercontent.com'].includes(url.hostname))throw Error('Archive requires an approved HTTPS release host');
                response=await fetchImpl(url,{signal:deadline.signal,redirect:'manual'});
                if(![301,302,303,307,308].includes(response.status))break;
                if(hop>=5)throw Error('Archive redirect limit');
                const next=response.headers.get('location');if(!next)throw Error('Missing archive redirect');
                await response.body?.cancel();url=new URL(next,url);
            }
            if(!response.ok)throw Error('Archive download failed');
            if(Number(response.headers.get('content-length'))>maxBytes)throw Error('Archive exceeds limit');
            input=response.body;
        } else {
            if(!(await lstat(source)).isFile())throw Error('Archive must be a regular file');
            input=createReadStream(source,{signal:deadline.signal});
        }
        const hash=createHash('sha256');let bytes=0;
        for await(const chunk of input){
            if(deadline.signal.aborted)throw Error('Archive deadline exceeded');
            bytes+=chunk.length;if(bytes>maxBytes)throw Error('Archive exceeds limit');
            hash.update(chunk);await output.writeFile(chunk);
        }
        if(deadline.signal.aborted)throw Error('Archive deadline exceeded');
        if(hash.digest('hex')!==expected)throw Error('Immutable published archive digest mismatch');
        return bytes;
    } finally {clearTimeout(timer);input?.destroy?.();await response?.body?.cancel().catch(()=>{});await output?.close();}
}
export async function scenarios(run, names=modes, results=[]) {
    for(const mode of names){
        const row={mode,seed:'not run',checkpoint:'not applicable',verify:'blocked'};
        results.push(row);
        const seed=await run('seed',mode);
        row.seed=seed.code===0&&!seed.stopped?'passed':'failed';
        if(row.seed==='failed')row.failure={step:'seed',...seed};
        // Code 2 denotes a fixture-ownership/setup boundary: do not continue mutation.
        if(seed.code===2)throw Error('Fixture safety failed; remaining scenarios not run');
        if(row.seed==='passed'){
            if(mode.startsWith('legacy-')){
                const crash=await run('crash',mode);
                row.checkpoint=crash.code===73&&!crash.stopped?'passed':'failed';
                if(row.checkpoint==='failed')row.failure={step:'checkpoint',...crash};
                if(crash.code===2)throw Error('Fixture safety failed; remaining scenarios not run');
            }
            if(row.checkpoint!=='failed'){
                const verify=await run('verify',mode);
                row.verify=verify.code===0&&!verify.stopped?'passed':'failed';
                if(row.verify==='failed')row.failure={step:'verify',...verify};
                if(verify.code===2)throw Error('Fixture safety failed; remaining scenarios not run');
            }
        }
    }
    return results;
}
export async function main(args=process.argv.slice(2)) {
    if(process.platform!=='win32'||process.arch!=='x64')throw Error('Published storage fixture requires Windows x64');
    if(args.length>1||args.some(arg=>!arg.startsWith('--archive=')||arg==='--archive='))throw Error('Only --archive=<verified published zip> is supported');
    const env=process.env;
    if(env.SUITE_TOOLCHAIN_READY!=='true'||!env.DOTNET_ROOT||!env.SUITE_TEST_TARGETS||!env.SUITE_DEPENDENCY_AUDIT)throw Error('Use the bootstrapped PowerShell entrypoint');
    const dotnet=join(env.DOTNET_ROOT,'dotnet.exe');
    const snapshot=JSON.parse(await readFile(env.SUITE_TEST_TARGETS,'utf8'));
    if(snapshot.policy!=='latest-stable'||snapshot.runId!==env.SUITE_TEST_RUN_ID||snapshot.targets?.jellyfin?.contractReviewed!==true||
       resolve(env.SUITE_JELLYFIN_PROPS||'.')!==join(dirname(resolve(env.SUITE_TEST_TARGETS)),'Jellyfin.Latest.props')||
       !(Date.now()-Date.parse(snapshot.resolvedAt)>=0&&Date.now()-Date.parse(snapshot.resolvedAt)<86400000))throw Error('Invalid current-run snapshot');
    const anchor=JSON.parse(await readFile(new URL('./notifications-published-upgrade-anchor.json',import.meta.url),'utf8'));
    const parent=join(repo,'artifacts');await mkdir(parent,{recursive:true});
    const {root,token}=await createFixture(parent);
    console.log('Published storage fixture: '+root);
    const report={version:1,anchor,runId:snapshot.runId,target:snapshot.targets.jellyfin,sourceHashes:{},setup:'failed',guardChecks:[],results:[],failures:[]};
    try {
        await assertOwner(root,token);
        for(const [name,path] of Object.entries({targets:env.SUITE_TEST_TARGETS,props:env.SUITE_JELLYFIN_PROPS,dependencyAudit:env.SUITE_DEPENDENCY_AUDIT}))
            report.sourceHashes[name]=createHash('sha256').update(await readFile(path)).digest('hex');
        for(const name of ['scripts/notifications-published-upgrade.mjs','scripts/test-notifications-published-upgrade.ps1',
            'scripts/notifications-published-upgrade-anchor.json','tests/notifications-published-upgrade/Program.cs',
            'tests/notifications-published-upgrade/PublishedUpgrade.csproj'])
            report.sourceHashes[name]=createHash('sha256').update(await readFile(join(repo,name))).digest('hex');
        const build=await child(dotnet,['build',join(repo,'tests/notifications-published-upgrade/PublishedUpgrade.csproj'),'-c','Release','--nologo','-nodeReuse:false'],{timeout:180000});
        if(build.code!==0||build.stopped)throw Error('Current fixture build failed or exceeded bounds');
        const dll=join(repo,'tests/notifications-published-upgrade/bin/Release/net10.0/PublishedUpgrade.dll');
        for(const name of (await readdir(dirname(dll))).filter(name=>name.endsWith('.dll')))
            report.sourceHashes[name]=createHash('sha256').update(await readFile(join(dirname(dll),name))).digest('hex');
        const run=(mode,name='pending')=>child(dotnet,[dll,mode,root,token,'v1',name]);
        for(const [name,invalid] of Object.entries({
            wrongOwner:[dll,'seed',root,randomUUID(),'v1','pending'],
            pathEscape:[dll,'seed',root,token,'v1','../outside'],
            unknownProtocol:[dll,'seed',root,token,'v2','pending']
        })){
            const rejected=await child(dotnet,invalid);
            report.guardChecks.push({name,status:rejected.code===2&&!rejected.stopped?'passed':'failed'});
            if(rejected.code!==2||rejected.stopped)throw Error('Child fixture ownership/protocol guards failed');
        }
        const safety=await run('safety');
        report.guardChecks.push({name:'archiveTraversalDuplicatesLinksBoundsCompletenessOverwrite',status:safety.code===0&&!safety.stopped?'passed':'failed'});
        if(safety.code!==0||safety.stopped)throw Error('Fixture/archive safety checks failed');
        await saveArchive(args.length?resolve(args[0].slice('--archive='.length)):new URL(anchor.url),join(root,'published.zip'),anchor.sha256);
        const extract=await run('extract');if(extract.code!==0||extract.stopped)throw Error('Published archive validation/extraction failed');
        report.setup='passed';
        await scenarios(run,modes,report.results);
        report.failures=report.results.filter(row=>row.seed!=='passed'||row.checkpoint==='failed'||row.verify!=='passed').map(row=>row.mode);
    } catch(error){report.failures.push(error.message);}
    report.notRun=modes.filter(mode=>!report.results.some(row=>row.mode===mode));
    await assertOwner(root,token);
    await writeFile(join(root,'results.json'),JSON.stringify(report,null,2),{flag:'wx'});
    for(const row of report.results)console.log(`${row.mode}: seed=${row.seed}, checkpoint=${row.checkpoint}, verify=${row.verify}`);
    if(report.failures.length)throw Error('FAILED: '+report.failures.join('; ')+'; results retained at '+root);
    console.log('PASS ten published-DLL storage upgrades; not installed-host, provider or power-loss certification.');
}
if(process.argv[1]&&import.meta.url===pathToFileURL(resolve(process.argv[1])).href)main().catch(error=>{console.error(error.message);process.exitCode=1;});
