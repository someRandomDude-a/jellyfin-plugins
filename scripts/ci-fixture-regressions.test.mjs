import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdir,mkdtemp,rm,readFile,writeFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {moveFixtureState} from './fixture-state-files.mjs';
import {verifyFixturePackage} from './fixture-package-integrity.mjs';
import {testResults} from './test-results.mjs';

test('independent acceptance groups all run and final failure lists every failed group',async()=>{
    const results=testResults(),visited=[],logs=[],original=console.error;
    console.error=(...values)=>logs.push(values.join(' '));
    try{
        await results.run('first',async()=>{visited.push('first');throw Error('first assertion');});
        await results.run('passing',async()=>{visited.push('passing');});
        await results.run('last',async()=>{visited.push('last');throw Error('last assertion');});
        assert.deepEqual(visited,['first','passing','last']);
        assert.throws(()=>results.finish(),/Failed test groups \(2\):\n- first\n- last/);
        assert(logs.some(line=>line.includes('first assertion')));assert(logs.some(line=>line.includes('last assertion')));
        const passing=testResults();await passing.run('ok',async()=>{});passing.finish();
    }finally{console.error=original;}
});
test('root runner records failures and reports only after every independent entry point',async()=>{
    const text=await readFile(new URL('./run-tests.ps1',import.meta.url),'utf8');
    assert(text.includes('$failures.Add($label)'));assert(text.includes('} catch {'));
    assert(text.indexOf('if ($failures.Count)')>text.indexOf('} finally { Pop-Location }'));
    const integration=await readFile(new URL('./integration.mjs',import.meta.url),'utf8');
    for(const name of ['public-link','public-onboarding','diagnostics','scoped-browser-commands'])assert(integration.includes("browserResults.run('"+name+"'"));
    assert(integration.indexOf('browserResults.finish()')>integration.indexOf("browserResults.run('scoped-browser-commands'"));
});

test('snapshot tests work alone on a fresh runner without an opencode temp parent',async()=>{
    const base=join(tmpdir(),'opencode');await mkdir(base,{recursive:true});const directory=await mkdtemp(join(base,'fresh-runner-'));
    const env={...process.env,TMPDIR:directory,TEMP:directory,TMP:directory};delete env.NODE_TEST_CONTEXT;
    try{const result=spawnSync(process.execPath,['--test','--test-reporter=spec',fileURLToPath(new URL('./latest-releases.test.mjs',import.meta.url))],{encoding:'utf8',env,timeout:30000});assert.equal(result.status,0,result.stdout+result.stderr);assert(result.stdout.includes('children use the same run snapshot'),result.stdout+result.stderr);}finally{await rm(directory,{recursive:true,force:true});}
});
test('Queue archive allowlist matches staged dependencies, including diagnostics',async()=>{
    const read=path=>readFile(new URL('../plugins/deletion-queue/scripts/'+path,import.meta.url),'utf8');
    const pack=await read('package.ps1'),check=await read('release-common.ps1');
    const names=code=>[...code.matchAll(/'([^']+\.(?:dll|json))'/g)].map(value=>value[1]).sort();
    const staged=names(pack.match(/\$keep = @\(([^]*?)\)\s*foreach/)[1]);
    const expected=names(check.match(/\$expected = @\(([^]*?)\)\s*\$archive/)[1]).filter(value=>value!=='meta.json');
    assert.deepEqual(expected,staged);assert(expected.includes('Jellyfin.Diagnostics.dll'));
});
test('Linux permission fallback stays offline and limited to stopped owned fixture state',async()=>{
    const root=resolve('owned-fixture/config'),source=join(root,'plugins/configurations/AccountHub/account-hub.db'),calls=[];
    const docker=(...args)=>{calls.push(args);return args[0]==='inspect'?'false':'';};
    await moveFixtureState(root,source,source+'.preserved',{container:'jellyfin-suite-test-1234abcd',docker,move:async()=>{throw Object.assign(Error(),{code:'EACCES'});}});
    assert.equal(calls.length,2);assert(calls[1].includes('--network=none'));assert(calls[1].includes('--read-only'));assert(calls[1].includes('plugins/configurations/AccountHub/account-hub.db.preserved'));
    await assert.rejects(moveFixtureState(root,resolve('../outside.db'),source,{container:'jellyfin-suite-test-1234abcd',docker}),/unscoped/);
    await assert.rejects(moveFixtureState(root,source,source+'.preserved',{container:'jellyfin-suite-test-1234abcd',docker:()=> 'true',move:async()=>{throw Object.assign(Error(),{code:'EPERM'});}}),/stopped/);
    await assert.rejects(moveFixtureState(root,source,source+'.preserved',{container:'jellyfin-suite-test-1234abcd',docker,move:async()=>{throw Object.assign(Error(),{code:'ENOENT'});}}),{code:'ENOENT'});
});
test('Rule storage recovery preserves only the matching SQLite file and sidecars', async () => {
    const root = resolve('owned-fixture/config'), db = join(root, 'data/automatic-deletion-requests/rules.sqlite3');
    const moves = [], options = { move: async (...args) => moves.push(args) };
    for (const suffix of ['', '-wal', '-shm', '-journal'])
        await moveFixtureState(root, db + suffix, db + suffix + '.preserved', options);
    for (const suffix of ['.installed', '.pending', '-wal'])
        await assert.rejects(moveFixtureState(root, db + suffix, db + '.preserved', options), /unscoped/);
    assert.equal(moves.length, 4);
});
test('Notifications recovery permits only its exact owned database and corresponding sidecar moves',async()=>{
    const root=resolve('owned-fixture/config'),database=join(root,'plugins/configurations/Notifications/notifications.db');
    for(const suffix of ['','-wal','-shm','-journal']){
        const calls=[],source=database+suffix;
        const docker=(...args)=>{calls.push(args);return args[0]==='inspect'?'false':'';};
        await moveFixtureState(root,source,source+'.preserved',{container:'jellyfin-suite-test-1234abcd',docker,move:async()=>{throw Object.assign(Error(),{code:'EACCES'});}});
        assert.equal(calls.length,2);assert(calls[1].includes('--network=none'));assert(calls[1].includes('--read-only'));
        assert(calls[1].includes('plugins/configurations/Notifications/notifications.db'+suffix+'.preserved'));
        await assert.rejects(moveFixtureState(root,source,source+'.preserved',{container:'jellyfin-suite-test-1234abcd',docker:()=> 'true',move:async()=>{throw Object.assign(Error(),{code:'EPERM'});}}),/stopped/);
    }
    let moved=false;const options={container:'jellyfin-suite-test-1234abcd',docker:()=>{throw Error('Unexpected Docker operation');},move:async()=>{moved=true;}};
    for(const [source,destination] of [
        [database,join(root,'plugins/configurations/AccountHub/account-hub.db.preserved')],
        [database+'-wal',database+'-shm.preserved'],
        [join(root,'plugins/configurations/Notifications/keys/key.xml'),database+'.preserved'],
        [join(root,'plugins/configurations/Notifications/other.db'),database+'.preserved'],
        [database,database+'.arbitrary'],
        [resolve(root,'../notifications.db'),database+'.preserved']
    ])await assert.rejects(moveFixtureState(root,source,destination,options),/unscoped/);
    assert.equal(moved,false,'Rejected paths must not reach either filesystem or Docker mutation');
});
test('installed fixtures reject changed package bytes and invalid native catalog checksums before extraction',async()=>{
    const base=join(tmpdir(),'opencode');await mkdir(base,{recursive:true});const root=await mkdtemp(join(base,'fixture-package-integrity-'));
    try{
        const file=join(root,'owned-candidate.zip'),bytes=Buffer.from('owned synthetic archive bytes');await writeFile(file,bytes);
        const checksum=createHash('md5').update(bytes).digest('hex');
        await verifyFixturePackage(file,checksum);await verifyFixturePackage(file,checksum.toUpperCase());
        await writeFile(file,Buffer.from('changed synthetic archive bytes'));
        await assert.rejects(verifyFixturePackage(file,checksum),/checksum mismatch/);
        for(const invalid of [undefined,'',checksum.slice(1),'not-a-digest'])await assert.rejects(verifyFixturePackage(join(root,'absent.zip'),invalid),/checksum is missing or invalid/);
        await writeFile(file,Buffer.alloc(0));await assert.rejects(verifyFixturePackage(file,createHash('md5').digest('hex')),/checksum mismatch/);
    }finally{await rm(root,{recursive:true,force:true});}
});
test('diagnostics recovery permits exact database preservation but never its installation marker or another store',async()=>{
    const root=resolve('owned-fixture/config'),source=join(root,'plugins/configurations/SuiteDiagnostics/diagnostics.db'),moved=[];
    const options={container:'jellyfin-suite-test-1234abcd',docker:()=>{throw Error('Unexpected Docker operation');},move:async(a,b)=>moved.push([a,b])};
    await moveFixtureState(root,source,source+'.preserved',options);assert.equal(moved.length,1);
    for(const [a,b] of [[source.replace('diagnostics.db','diagnostics.installed'),source+'.preserved'],[source,join(root,'plugins/configurations/Notifications/notifications.db.preserved')],[source,source+'.unreviewed']])
        await assert.rejects(moveFixtureState(root,a,b,options),/unscoped/);
    assert.equal(moved.length,1);
});
