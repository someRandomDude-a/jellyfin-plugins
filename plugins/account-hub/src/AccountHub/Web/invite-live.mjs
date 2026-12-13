const units = [[31536000000, 'year'], [2592000000, 'month'], [604800000, 'week'],
    [86400000, 'day'], [3600000, 'hour'], [60000, 'minute']];
const relative = new Intl.RelativeTimeFormat(undefined, { style: 'long' });

export function invitationTime(value, now = Date.now()) {
    if (!Number.isFinite(value)) return 'Not started';
    const delta = value - now;
    const unit = units.find(([size]) => Math.abs(delta) >= size);
    return unit ? relative.format(Math.sign(delta) * Math.floor(Math.abs(delta) / unit[0]), unit[1])
        : delta > 0 ? 'In <1 minute' : 'Just now';
}

export function watchInvitations(base, token, signal, invalidated) {
    let stream, retry, failures = 0;
    function stop() {
        clearTimeout(retry);
        stream?.abort();
        stream = null;
    }
    async function start() {
        if (stream || signal.aborted || document.hidden || !token()) return;
        const connection = new AbortController();
        stream = connection;
        let wait = 0;
        try {
            const response = await fetch(new URL('api/v1/self/invites/live', base), {
                signal: connection.signal, cache: 'no-store', credentials: 'omit',
                headers: { Authorization: 'MediaBrowser Token="' + token() + '"' }
            });
            if (response.status === 401 || response.status === 403) { failures = 5; return; }
            if (response.status === 429) wait = Math.min(60, Number(response.headers.get('Retry-After')) || 10);
            if (!response.ok || !response.body) throw Error('Live invitations unavailable');
            const reader = response.body.getReader(), decoder = new TextDecoder();
            let pending = '';
            for (;;) {
                const { value, done } = await reader.read();
                if (done) break;
                pending += decoder.decode(value, { stream: true });
                let end;
                while ((end = pending.indexOf('\n\n')) !== -1) {
                    const message = pending.slice(0, end);
                    pending = pending.slice(end + 2);
                    if (!token() || connection.signal.aborted) return;
                    if (message === 'data: ready') {
                        invalidated();
                    } else if (message === 'data: changed') {
                        failures = 0;
                        invalidated();
                    } else if (message === ': keepalive') failures = 0;
                }
                if (pending.length > 4096) throw Error('Unexpected invitation stream');
            }
        } catch { /* Reconnect the read stream, never replay a command. */ }
        finally {
            connection.abort();
            if (stream === connection) {
                stream = null;
                if (!signal.aborted && !document.hidden && ++failures <= 5)
                    retry = setTimeout(start, Math.max(wait, 2 ** failures) * 1000 + Math.random() * 500);
            }
        }
    }
    function visibility() {
        if (document.hidden) stop();
        else { stop(); failures = 0; void start(); }
    }
    signal.addEventListener('abort', stop, { once: true });
    document.addEventListener('visibilitychange', visibility, { signal });
    void start();
}
