package com.wisp.config;

import org.springframework.stereotype.Component;





@Component
public class DeletePolicy {

    private volatile boolean allowDeleteOthers;

    public DeletePolicy(AppProperties properties) {
        this.allowDeleteOthers = properties.allowDeleteOthersMessages();
    }

    public boolean isAllowDeleteOthers() {
        return allowDeleteOthers;
    }

    public void setAllowDeleteOthers(boolean allowDeleteOthers) {
        this.allowDeleteOthers = allowDeleteOthers;
    }
}
