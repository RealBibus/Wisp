package com.wisp.service.builtin;

import org.junit.jupiter.api.Test;

import static org.assertj.core.api.Assertions.assertThat;

class BuiltinBotServiceTest {

    @Test
    void onlyOfficialBotIsMarkedAsSystem() {
        assertThat(BuiltinBotService.isSystemBotUsername(BuiltinBotService.OFFICIAL_USERNAME)).isTrue();
        assertThat(BuiltinBotService.isSystemBotUsername(BuiltinBotService.TEST_BOT_USERNAME)).isFalse();
        assertThat(BuiltinBotService.isSystemBotUsername("ordinary_user")).isFalse();
        assertThat(BuiltinBotService.isSystemBotUsername(null)).isFalse();
    }
}
