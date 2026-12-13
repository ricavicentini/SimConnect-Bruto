const storageKey = 'simconnect.hud-layout.v1';
const columns = 3;
const defaultLayout = ['rudder', 'aileron', 'elevator', 'flaps', 'gear', null];
const grid = document.querySelector('#hud-grid');
const editor = document.querySelector('#hud-editor');
const editButton = document.querySelector('#edit-hud');
const addForm = document.querySelector('#hud-add-form');
const componentSelect = document.querySelector('#hud-component');
const announcement = document.querySelector('#hud-layout-status');
const emptyMessage = document.querySelector('#hud-empty');
const panels = new Map([...grid.querySelectorAll('[data-component]')].map(panel => [
    panel.dataset.component,
    { panel, title: panel.querySelector('h2').textContent }
]));

let layout = loadLayout();
let moving = null;

function loadLayout() {
    try {
        const saved = JSON.parse(localStorage.getItem(storageKey));
        if (Array.isArray(saved) && saved.length === defaultLayout.length) {
            const ids = saved.filter(id => id !== null);
            if (ids.every(id => panels.has(id)) && new Set(ids).size === ids.length) return saved;
        }
    } catch {
        // The editor can still be used with storage disabled or cleared.
    }
    return [...defaultLayout];
}

function saveLayout(message) {
    try {
        localStorage.setItem(storageKey, JSON.stringify(layout));
    } catch {
        message += ' O navegador não salvou o layout para a próxima visita.';
    }
    announcement.textContent = message;
    renderLayout();
}

function place(element, index, span = 1) {
    element.style.gridColumn = `${index % columns + 1} / span ${span}`;
    element.style.gridRow = Math.floor(index / columns) + 1;
}

function positionLabel(index) {
    return `linha ${Math.floor(index / columns) + 1}, coluna ${index % columns + 1}`;
}

function renderLayout() {
    for (const [id, { panel }] of panels) panel.hidden = !layout.includes(id);

    layout.forEach((id, index) => {
        if (id === null) return;
        const { panel } = panels.get(id);
        const canExpand = id === 'gear' && index % columns !== columns - 1 && layout[index + 1] === null;
        place(panel, index, canExpand ? 2 : 1);
        grid.append(panel);
    });

    componentSelect.replaceChildren();
    for (const [id, { title }] of panels) {
        if (!layout.includes(id)) componentSelect.add(new Option(title, id));
    }
    addForm.hidden = componentSelect.options.length === 0;
    emptyMessage.hidden = layout.some(id => id !== null);
}

function selectPanel(id, focusTarget = false) {
    moving = id;
    for (const [panelId, panel] of panels) {
        panel.moveButton.setAttribute('aria-pressed', String(panelId === id));
    }
    targets.forEach((target, index) => {
        const destination = layout[index];
        target.hidden = id === null;
        target.textContent = destination === id ? 'Manter aqui' : 'Mover para cá';
        const title = destination === null ? 'Posição livre' : panels.get(destination).title;
        target.setAttribute('aria-label', `${target.textContent}, ${positionLabel(index)}. ${title}.`);
        target.classList.remove('is-targeted');
    });
    if (focusTarget) targets[layout.indexOf(id)].focus();
}

function movePanel(index) {
    if (moving === null) return;
    const id = moving;
    const from = layout.indexOf(id);
    selectPanel(null);
    if (from !== index) {
        [layout[from], layout[index]] = [layout[index], layout[from]];
        saveLayout(`${panels.get(id).title} movido para ${positionLabel(index)}.`);
    }
    panels.get(id).moveButton.focus({ preventScroll: true });
}

const targets = defaultLayout.map((_, index) => {
    const target = document.createElement('button');
    target.type = 'button';
    target.hidden = true;
    target.className = 'hud-drop-target';
    target.addEventListener('click', () => movePanel(index));
    place(target, index);
    grid.append(target);
    return target;
});

function dropTarget(event) {
    const element = document.elementFromPoint(event.clientX, event.clientY);
    return element?.closest('.hud-drop-target');
}

let drag = null;
let draggedButton = null;
let scrollFrame = 0;

function markTarget(event) {
    const activeTarget = dropTarget(event);
    targets.forEach(target => target.classList.toggle('is-targeted', target === activeTarget));
}

function scrollAtEdge() {
    scrollFrame = 0;
    if (!drag?.latest) return;
    const edge = 36;
    const y = drag.latest.clientY;
    const distance = Math.max(0, y - (window.innerHeight - edge)) - Math.max(0, edge - y);
    if (distance === 0) return;

    const previousScroll = window.scrollY;
    window.scrollBy(0, Math.sign(distance) * Math.max(1, Math.round(Math.abs(distance) / 3)));
    markTarget(drag.latest);
    if (window.scrollY !== previousScroll) scrollFrame = requestAnimationFrame(scrollAtEdge);
}

function stopDrag(event) {
    if (drag?.pointerId !== event.pointerId) return;
    drag = null;
    cancelAnimationFrame(scrollFrame);
    scrollFrame = 0;
    if (!draggedButton) return;

    const index = event.type === 'pointerup' ? targets.indexOf(dropTarget(event)) : -1;
    if (index >= 0) movePanel(index);
    else selectPanel(null);
}

document.addEventListener('pointermove', event => {
    if (drag?.pointerId !== event.pointerId) return;
    if (!draggedButton && Math.hypot(event.clientX - drag.x, event.clientY - drag.y) < 8) return;
    if (!draggedButton) {
        draggedButton = drag.button;
        selectPanel(drag.id);
    }
    drag.latest = event;
    markTarget(event);
    if (!scrollFrame) scrollFrame = requestAnimationFrame(scrollAtEdge);
});
document.addEventListener('pointerup', stopDrag);
document.addEventListener('pointercancel', stopDrag);

function enableDrag(button, id) {
    button.addEventListener('click', event => {
        if (draggedButton !== button || event.detail === 0) selectPanel(id, true);
        draggedButton = null;
    });
    button.addEventListener('pointerdown', event => {
        if (!event.isPrimary || event.button !== 0 || drag) return;
        drag = { id, button, pointerId: event.pointerId, x: event.clientX, y: event.clientY };
        draggedButton = null;
        button.setPointerCapture(event.pointerId);
    });
}
for (const [id, component] of panels) {
    const actions = document.createElement('div');
    actions.className = 'hud-panel-actions';
    const moveButton = document.createElement('button');
    moveButton.type = 'button';
    moveButton.textContent = 'Mover';
    moveButton.className = 'hud-move';
    moveButton.setAttribute('aria-label', `Mover ${component.title}`);
    moveButton.setAttribute('aria-pressed', 'false');
    moveButton.setAttribute('aria-describedby', 'hud-edit-help');
    component.moveButton = moveButton;
    enableDrag(moveButton, id);

    const remove = document.createElement('button');
    remove.type = 'button';
    remove.textContent = 'Remover';
    remove.setAttribute('aria-label', `Remover ${component.title}`);
    remove.addEventListener('click', () => {
        selectPanel(null);
        layout[layout.indexOf(id)] = null;
        saveLayout(`${component.title} removido do HUD.`);
        componentSelect.value = id;
        componentSelect.focus();
    });
    actions.append(moveButton, remove);
    component.panel.prepend(actions);
}

editButton.addEventListener('click', () => {
    const editing = editor.hidden;
    selectPanel(null);
    editor.hidden = !editing;
    grid.classList.toggle('is-editing', editing);
    editButton.setAttribute('aria-expanded', String(editing));
    editButton.textContent = editing ? 'Concluir' : 'Editar HUD';
});

addForm.addEventListener('submit', event => {
    event.preventDefault();
    const id = componentSelect.value;
    const index = layout.indexOf(null);
    if (index === -1 || !panels.has(id) || layout.includes(id)) return;
    selectPanel(null);
    layout[index] = id;
    saveLayout(`${panels.get(id).title} adicionado na ${positionLabel(index)}.`);
    panels.get(id).moveButton.focus();
});

document.addEventListener('keydown', event => {
    if (event.key !== 'Escape' || moving === null) return;
    const { moveButton } = panels.get(moving);
    selectPanel(null);
    moveButton.focus();
});

renderLayout();
editButton.hidden = false;
