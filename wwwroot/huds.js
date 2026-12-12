const statusLine = document.querySelector('#status');
const variables = document.querySelector('#variables');
const trimControls = document.querySelector('#trim-controls');
const centerTrim = document.querySelector('#center-trim');
const trimStatus = document.querySelector('#trim-status');
const histories = new Map();
let canCenter = false;
let sending = false;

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
    group.append(history);
    histories.set(name, history);
    variables.append(group);
}

async function refresh() {
    try {
        const response = await fetch('/samples', { cache: 'no-store' });
        if (!response.ok) throw new Error(response.status);
        const { status, isError, units, samples, rudderTrimAvailable } = await response.json();
        statusLine.textContent = status;
        statusLine.classList.toggle('error', isError);
        for (const [name, unit] of Object.entries(units)) {
            if (!histories.has(name)) createVariable(name, unit);
            histories.get(name).textContent = samples.map(({ receivedAt, values }) =>
                `${receivedAt}  ${values[name]}`).join('\n');
        }
        canCenter = rudderTrimAvailable;
    } catch {
        statusLine.textContent = 'Sem conexão com o programa no PC. Tentando novamente…';
        statusLine.classList.remove('error');
        for (const history of histories.values()) history.textContent = '';
        canCenter = false;
    } finally {
        centerTrim.disabled = sending || !canCenter;
        setTimeout(refresh, 1000);
    }
}
refresh();
