const statusLine = document.querySelector('#status');
const variables = document.querySelector('#variables');
const trimControls = document.querySelector('#trim-controls');
const centerTrim = document.querySelector('#center-trim');
const trimStatus = document.querySelector('#trim-status');
const autoCenterControls = document.querySelector('#rudder-release-controls');
const autoCenter = document.querySelector('#rudder-release');
const autoCenterStatus = document.querySelector('#rudder-release-status');
const histories = new Map();
let canCenter = false;
let sending = false;
let savingAutoCenter = false;
let autoCenterState = null;

function renderAutoCenter() {
    autoCenter.disabled = savingAutoCenter || !autoCenterState?.available;
    if (savingAutoCenter) return;
    autoCenter.checked = autoCenterState?.enabled ?? false;
    const message = autoCenterState?.message ?? '';
    if (autoCenterStatus.textContent !== message) autoCenterStatus.textContent = message;
}

autoCenter.addEventListener('change', async () => {
    savingAutoCenter = true;
    renderAutoCenter();
    let errorMessage;
    try {
        const response = await fetch('/rudder/auto-center', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ enabled: autoCenter.checked })
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.message);
        autoCenterState = result;
    } catch (error) {
        errorMessage = error.message || 'Não foi possível atualizar a centralização automática.';
    } finally {
        savingAutoCenter = false;
        renderAutoCenter();
        if (errorMessage) autoCenterStatus.textContent = errorMessage;
    }
});

centerTrim.addEventListener('click', async () => {
    sending = true;
    centerTrim.disabled = true;
    trimStatus.textContent = 'Enviando…';
    try {
        const response = await fetch('/rudder-trim/center', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: '{}'
        });
        const { message } = await response.json();
        trimStatus.textContent = message;
    } catch {
        trimStatus.textContent = 'Não foi possível obter a resposta do programa.';
    } finally {
        sending = false;
        centerTrim.disabled = !canCenter;
    }
});

function createVariable(name, unit) {
    const group = document.createElement('div');
    group.className = 'variable';
    const heading = document.createElement('h2');
    heading.textContent = name;
    const unitLabel = document.createElement('small');
    unitLabel.textContent = unit;
    const history = document.createElement('pre');
    group.append(heading, unitLabel);
    if (name === 'RUDDER TRIM') {
        trimControls.hidden = false;
        group.append(trimControls);
    }
    if (name === 'RUDDER POSITION') {
        autoCenterControls.hidden = false;
        group.append(autoCenterControls);
    }
    group.append(history);
    histories.set(name, history);
    variables.append(group);
}

async function refresh() {
    try {
        const response = await fetch('/samples', { cache: 'no-store' });
        if (!response.ok) throw new Error(response.status);
        const { status, isError, units, samples, rudderTrimAvailable, rudderRelease } = await response.json();
        statusLine.textContent = status;
        statusLine.classList.toggle('error', isError);
        for (const [name, unit] of Object.entries(units)) {
            if (!histories.has(name)) createVariable(name, unit);
            histories.get(name).textContent = samples.map(({ receivedAt, values }) =>
                `${receivedAt}  ${values[name]}`).join('\n');
        }
        canCenter = rudderTrimAvailable;
        if (!savingAutoCenter) autoCenterState = rudderRelease;
    } catch {
        statusLine.textContent = 'Sem conexão com o programa no PC. Tentando novamente…';
        statusLine.classList.remove('error');
        for (const history of histories.values()) history.textContent = '';
        canCenter = false;
        if (!savingAutoCenter) autoCenterState = null;
    } finally {
        centerTrim.disabled = sending || !canCenter;
        renderAutoCenter();
        setTimeout(refresh, 1000);
    }
}
refresh();
