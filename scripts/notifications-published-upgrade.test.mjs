import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, mkdtemp, readFile, rm, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { assertOwner, child, createFixture, modes, noLinks, saveArchive, scenarios } from './notifications-published-upgrade.mjs';

async function fixture(t) {
    const parent=join(tmpdir(),'opencode');await mkdir(parent,{recursive:true});
    const directory=await mkdtemp(join(parent,'published-upgrade-safety-'));
    t.after(()=>rm(directory,{recursive:true,force:true}));return directory;
}
const digest=value=>createHash('sha256').update(value).digest('hex');
test('published upgrade ownership rejects wrong markers and linked roots without touching other data',async t=>{
    const parent=await fixture(t),{root,token}=await createFixture(parent);
    await assertOwner(root,token);
    await assert.rejects(assertOwner(root,'00000000-0000-0000-0000-000000000000'),/owner/);
    const outside=join(parent,'original.txt');await writeFile(outside,'preserve');
    const link=join(parent,'linked');await symlink(root,link,'junction');
    await assert.rejects(noLinks(link),/links/);
    await writeFile(join(root,'owner.json'),JSON.stringify({version:2,token}));
    await assert.rejects(assertOwner(root,token),/owner/);
    assert.equal(await readFile(outside,'utf8'),'preserve');
});
test('published archive copy enforces digest/size, preserves failed bytes and refuses overwrite',async t=>{
    const root=await fixture(t),source=join(root,'source.zip');await writeFile(source,'published bytes');
    const target=join(root,'archive.zip');
    assert.equal(await saveArchive(source,target,digest('published bytes')),15);
    await assert.rejects(saveArchive(source,target,digest('published bytes')),/EEXIST/);
    await assert.rejects(saveArchive(source,join(root,'corrupt.zip'),'0'.repeat(64)),/digest/);
    assert.equal(await readFile(join(root,'corrupt.zip'),'utf8'),'published bytes');
    await assert.rejects(saveArchive(source,join(root,'oversize.zip'),digest('published bytes'),{maxBytes:2}),/limit/);
    assert.equal(await readFile(source,'utf8'),'published bytes');
});
test('archive redirects cannot downgrade TLS or leave approved release hosts',async t=>{
    const root=await fixture(t);
    for(const [index,location] of ['http://github.com/release','https://untrusted.test/archive'].entries()){
        let calls=0;
        await assert.rejects(saveArchive(new URL('https://github.com/fixture'),join(root,index+'.zip'),'0'.repeat(64),{
            fetchImpl:async()=>{calls++;return new Response(null,{status:302,headers:{location}});}
        }),/approved HTTPS/);
        assert.equal(calls,1);
    }
});
test('archive deadline covers slow response bodies, not just response headers',async t=>{
    const root=await fixture(t);let aborted=false;
    await assert.rejects(saveArchive(new URL('https://github.com/fixture'),join(root,'slow.zip'),'0'.repeat(64),{
        timeout:100,
        fetchImpl:async(url,{signal})=>new Response(new ReadableStream({start(controller){
            controller.enqueue(new Uint8Array([1]));
            signal.addEventListener('abort',()=>{aborted=true;controller.error(Error('body aborted'));},{once:true});
        }}))
    }),/aborted|deadline/);
    assert.equal(aborted,true);
});
test('child execution bounds time and output and recognizes expected exit codes',async()=>{
    const timed=await child(process.execPath,['-e','setInterval(()=>{},1000)'],{timeout:300});
    assert.equal(timed.stopped,'timeout');
    const noisy=await child(process.execPath,['-e',"process.stdout.write('x'.repeat(100000));setInterval(()=>{},1000)"],{maxOutput:1024});
    assert.equal(noisy.stopped,'output limit');
    const exited=await child(process.execPath,['-e','process.exit(73)']);assert.equal(exited.code,73);assert.equal(exited.stopped,'');
});
test('independent scenarios continue but failed prerequisites block dependent checks',async()=>{
    const calls=[];
    const rows=await scenarios(async(step,mode)=>{calls.push([step,mode]);return{code:mode==='failed'&&step==='seed'?1:mode==='legacy-staged'&&step==='crash'?1:0,stopped:''};},['failed','legacy-staged','sent']);
    assert.deepEqual(rows.map(row=>row.verify),['blocked','blocked','passed']);
    assert.deepEqual(calls,[['seed','failed'],['seed','legacy-staged'],['crash','legacy-staged'],['seed','sent'],['verify','sent']]);
});
test('fixture safety failures stop immediately and retain completed scenario results',async()=>{
    const rows=[],calls=[];
    await assert.rejects(scenarios(async(step,mode)=>{calls.push([step,mode]);return{code:mode==='failed'?2:0,stopped:''};},['sent','failed','pending'],rows),/safety/);
    assert.equal(rows[0].verify,'passed');assert.equal(rows[1].seed,'failed');assert(!calls.some(([,mode])=>mode==='pending'));
    assert.equal(modes.length,10);
});
