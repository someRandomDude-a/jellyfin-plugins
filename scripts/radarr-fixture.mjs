import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { createWriteStream } from 'node:fs';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { releaseVersion } from './latest-releases.mjs';

// LinuxServer's update feed can trail GitHub stable. Use its pinned init and
// system libraries, with only the verified upstream application in the image.
export async function buildRadarrFixture(target, tag, request = fetch) {
    const version = releaseVersion(target.tag);
    const url = `https://github.com/Radarr/Radarr/releases/download/${target.tag}/Radarr.master.${version}.linux-musl-core-x64.tar.gz`;
    if (target.version !== version || target.downloadUrl !== url || !/^[a-f0-9]{64}$/.test(target.sha256) ||
        target.platform !== 'linux/amd64' || !/^lscr\.io\/linuxserver\/radarr@sha256:[a-f0-9]{64}$/.test(target.imageDigest))
        throw Error('Unexpected Radarr fixture target');
    const root = join(tmpdir(), 'opencode');
    await mkdir(root, { recursive: true });
    const dir = await mkdtemp(join(root, 'radarr-'));
    try {
        const signal = AbortSignal.timeout(180000);
        const response = await request(url, { signal, redirect: 'follow' });
        if (!response.ok || !response.body || !response.url.startsWith('https://')) throw Error('Radarr archive download failed');
        const hash = createHash('sha256');
        let bytes = 0;
        await pipeline(response.body, async function* (chunks) {
            for await (const chunk of chunks) {
                bytes += chunk.length;
                if (bytes > 256 * 1024 * 1024) throw Error('Radarr archive exceeds size limit');
                hash.update(chunk);
                yield chunk;
            }
        }, createWriteStream(join(dir, 'release.tar.gz'), { flags: 'wx' }), { signal });
        if (hash.digest('hex') !== target.sha256) throw Error('Radarr archive digest mismatch');
        await writeFile(join(dir, 'Dockerfile'), `FROM ${target.imageDigest}
COPY release.tar.gz /tmp/release.tar.gz
RUN rm -rf /app/radarr/bin && mkdir /app/radarr/bin && tar xzf /tmp/release.tar.gz -C /app/radarr/bin --strip-components=1 && test -x /app/radarr/bin/Radarr && rm -rf /app/radarr/bin/Radarr.Update /tmp/release.tar.gz
`);
        execFileSync('docker', ['build', '--network=none', '--no-cache', '--platform=linux/amd64', '-t', tag, dir],
            { timeout: 300000, stdio: ['ignore', 'inherit', 'inherit'] });
    } finally {
        await rm(dir, { recursive: true, force: true });
    }
}
