// Editor de pesquisas: avisa ao sair da página com alterações ainda não salvas (o rascunho salva sozinho em segundos).
window.mcEditor = {
    sujo: false,
    setDirty: function (v) { window.mcEditor.sujo = !!v; }
};
window.addEventListener('beforeunload', function (e) {
    if (window.mcEditor.sujo) { e.preventDefault(); e.returnValue = ''; }
});
