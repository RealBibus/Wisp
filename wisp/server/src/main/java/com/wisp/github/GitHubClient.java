package com.wisp.github;





public interface GitHubClient {

    record Profile(
            long id,
            String login,
            String name,
            String avatarUrl
    ) {
    }

    Profile authenticate(String code);
}
